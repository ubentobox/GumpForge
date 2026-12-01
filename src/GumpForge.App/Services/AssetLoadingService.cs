using Avalonia.Threading;
using GumpForge.App.Helpers;
using GumpForge.App.ViewModels;
using GumpForge.Core.Models;
using GumpForge.Core.Services;
using GumpForge.Formats.Mul;
using GumpForge.Formats.Uop;
using System.Security.Cryptography;

namespace GumpForge.App.Services;

/// <summary>
/// Service responsible for loading gump art from MUL or UOP files into the Asset Browser.
/// Decodes and downscales thumbnails on a background thread, updates UI safely without
/// O(N^2) container thrashing, supports cancellation, and computes per-asset hashes.
/// </summary>
public class AssetLoadingService : IDisposable
{
    private readonly AssetBrowserViewModel _browser;
    private readonly AssetCache _cache;
    private GumpMulReader? _reader;
    private GumpUopReader? _uopReader;

    public AssetLoadingService(AssetBrowserViewModel browser, AssetCache cache)
    {
        _browser = browser;
        _cache = cache;
    }

    /// <summary>
    /// Loads gump art assets from the specified client data folder (MUL or gumpartLegacyMUL.uop).
    /// </summary>
    public async Task LoadFromClientFolderAsync(string dataFolderPath, ShardProfile? profile = null, CancellationToken ct = default)
    {
        var indexFile = FindFile(dataFolderPath, "gumpidx.mul");
        var dataFile = FindFile(dataFolderPath, "gumpart.mul");
        var uopFile = (indexFile is null || dataFile is null)
            ? FindFile(dataFolderPath, "gumpartLegacyMUL.uop")
            : null;

        if ((indexFile is null || dataFile is null) && uopFile is null)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _browser.LoadingStatusText = "No gump art files found in client folder";
                _browser.IsLoading = false;
            });
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _browser.LoadingStatusText = "⏳ Scanning gump index...";
            _browser.IsLoading = true;
            _browser.TotalAssets = 0;
            _browser.FilteredCount = 0;
            _browser.AllThumbnails.Clear();
            _browser.Thumbnails.Clear();
        });

        var previousHashes = profile?.AssetHashes.ToDictionary(kv => kv.Key, kv => kv.Value)
                             ?? new Dictionary<int, string>();
        var newHashes = new Dictionary<int, string>();

        try
        {
            _reader?.Dispose();
            _reader = null;
            _uopReader?.Dispose();
            _uopReader = null;

            bool useUop = uopFile is not null;
            var validIds = new List<int>();

            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (useUop)
                {
                    _uopReader = new GumpUopReader(uopFile!);
                    foreach (var id in _uopReader.GetValidGumpIds())
                    {
                        ct.ThrowIfCancellationRequested();
                        validIds.Add(id);
                        if (validIds.Count >= 50000) break;
                    }
                }
                else
                {
                    _reader = new GumpMulReader(indexFile!, dataFile!);
                    foreach (var id in _reader.GetValidGumpIds())
                    {
                        ct.ThrowIfCancellationRequested();
                        validIds.Add(id);
                        if (validIds.Count >= 50000) break;
                    }
                }
            }, ct);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _browser.TotalAssets = validIds.Count;
                _browser.LoadingStatusText = $"⏳ Loading 0 / {validIds.Count} assets...";
            });

            const int batchSize = 300;
            bool firstPageShown = false;
            int processed = 0;

            for (int i = 0; i < validIds.Count; i += batchSize)
            {
                ct.ThrowIfCancellationRequested();
                int count = Math.Min(batchSize, validIds.Count - i);
                var batch = validIds.GetRange(i, count);
                var thumbnails = new List<AssetThumbnail>(count);

                await Task.Run(() =>
                {
                    foreach (var id in batch)
                    {
                        ct.ThrowIfCancellationRequested();
                        bool isValid = false;
                        int width = 0;
                        int height = 0;
                        byte[]? pixelData = null;

                        if (useUop)
                        {
                            var uopEntry = _uopReader?.ReadGump(id);
                            if (uopEntry is not null && uopEntry.IsValid)
                            {
                                isValid = true;
                                width = uopEntry.Width;
                                height = uopEntry.Height;
                                pixelData = uopEntry.PixelData;
                            }
                        }
                        else
                        {
                            var mulEntry = _reader?.ReadGump(id);
                            if (mulEntry is not null && mulEntry.IsValid)
                            {
                                isValid = true;
                                width = mulEntry.Width;
                                height = mulEntry.Height;
                                pixelData = mulEntry.PixelData;
                            }
                        }

                        if (isValid && pixelData is not null)
                        {
                            var status = AssetStatus.None;
                            if (profile is not null)
                            {
                                var hash = ComputeHash(pixelData);
                                newHashes[id] = hash;

                                if (!previousHashes.TryGetValue(id, out var prevHash))
                                    status = AssetStatus.New;
                                else if (prevHash != hash)
                                    status = AssetStatus.Changed;
                            }

                            // Downscale thumbnail on background thread so UI creation is instant & low-RAM
                            var thumbPixels = BitmapHelper.DownscaleRgba(
                                pixelData, width, height, 56, out int thumbW, out int thumbH);

                            thumbnails.Add(new AssetThumbnail
                            {
                                GumpId = id,
                                Width = width,
                                Height = height,
                                ThumbnailWidth = thumbW,
                                ThumbnailHeight = thumbH,
                                ThumbnailPixels = thumbPixels,
                                Status = status
                            });
                        }
                    }
                }, ct);

                processed += count;
                ct.ThrowIfCancellationRequested();

                bool showInitialPage = !firstPageShown && thumbnails.Count > 0;
                if (showInitialPage)
                    firstPageShown = true;

                int progressSnapshot = processed;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    foreach (var thumb in thumbnails)
                        _browser.AllThumbnails.Add(thumb);

                    _browser.LoadingStatusText = $"⏳ Loading {progressSnapshot} / {validIds.Count} assets...";

                    // Populate Page 1 immediately on first batch, without tearing down/rebuilding on every batch
                    if (showInitialPage)
                        _browser.ApplyFilter(resetPage: true);
                });
            }

            if (profile is not null && !ct.IsCancellationRequested)
            {
                profile.AssetHashes = newHashes;
            }

            if (!ct.IsCancellationRequested)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    _browser.TotalAssets = _browser.AllThumbnails.Count;
                    _browser.ApplyFilter(resetPage: false);
                });
            }
        }
        catch (OperationCanceledException)
        {
            // Replaced by a newer folder load — exit cleanly
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error loading gump art: {ex.Message}");
            if (!ct.IsCancellationRequested)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    _browser.LoadingStatusText = $"⚠ Error loading assets: {ex.Message}";
                });
            }
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                await Dispatcher.UIThread.InvokeAsync(() => _browser.IsLoading = false);
        }
    }

    private static string ComputeHash(byte[] pixelData)
    {
        var hash = SHA256.HashData(pixelData);
        return Convert.ToHexString(hash, 0, 6);
    }

    private static string? FindFile(string folder, string fileName)
    {
        var path = Path.Combine(folder, fileName);
        if (File.Exists(path)) return path;

        try
        {
            return Directory.GetFiles(folder)
                .FirstOrDefault(f => Path.GetFileName(f).Equals(fileName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        _reader?.Dispose();
        _uopReader?.Dispose();
    }
}
