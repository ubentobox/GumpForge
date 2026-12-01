using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Dock.Model.Core;
using GumpForge.App.ViewModels;
using GumpForge.App.Controls;
using GumpForge.Core.Models;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using TextMateSharp.Grammars;

namespace GumpForge.App.Views;

public partial class MainWindow : Window
{
    // Drag state for Asset Browser → Canvas
    private AssetThumbnail? _draggedThumbnail;
    private bool _isAssetDragging;
    private Point _assetDragStart;

    // TextMate installation for syntax highlighting
    private TextMate.Installation? _textMateInstallation;
    private bool _isUpdatingEditor;
    private TextEditor? _initializedEditor;
    private bool _vmCodeSubscribed;
    private bool _vmEventsSubscribed;

    // Live docked view instances (Dock.Avalonia instantiates Tool/Document Content dynamically)
    private AssetBrowserView? _assetBrowserView;
    private CanvasView? _canvasView;
    private CodePanelView? _codePanelView;
    private LayersView? _layersView;
    private PropertiesView? _propertiesView;

    public MainWindow()
    {
        InitializeComponent();
        KeyDown += OnWindowKeyDown;
        DataContextChanged += OnMainWindowDataContextChanged;

        // Set up menus and any already-attached docked views
        Loaded += (_, _) =>
        {
            WireTagsMenuHandlers();
            InitializeCodeEditor();
            PushDataContextToDockedViews();
            Avalonia.Threading.Dispatcher.UIThread.Post(
                PushDataContextToDockedViews,
                Avalonia.Threading.DispatcherPriority.Loaded);
        };
    }

    private AssetBrowserView? AssetBrowser => _assetBrowserView ?? AssetBrowserViewControl;
    private CanvasView? CanvasView => _canvasView ?? CanvasViewControl;
    private CodePanelView? CodePanel => _codePanelView ?? CodePanelViewControl;
    private LayersView? Layers => _layersView ?? LayersViewControl;
    private PropertiesView? PropertiesPanel => _propertiesView ?? PropertiesViewControl;

    private void OnMainWindowDataContextChanged(object? sender, EventArgs e)
    {
        PushDataContextToDockedViews();
        SubscribeViewModelEvents();
        InitializeCodeEditor();
    }

    private void PushDataContextToDockedViews()
    {
        if (DataContext is not MainWindowViewModel vm) return;

        // Propagate ViewModel into Dock layout models and any live visual descendants
        var dock = this.FindControl<Dock.Avalonia.Controls.DockControl>("MainDockControl");
        if (dock is not null)
        {
            dock.DefaultContext = vm;
            if (dock.Layout is not null)
                PropagateDockContext(dock.Layout, vm);

            foreach (var desc in dock.GetVisualDescendants())
            {
                switch (desc)
                {
                    case AssetBrowserView abv when !ReferenceEquals(_assetBrowserView, abv):
                        RegisterAssetBrowserView(abv);
                        break;
                    case CanvasView cv when !ReferenceEquals(_canvasView, cv):
                        RegisterCanvasView(cv);
                        break;
                    case CodePanelView cpv when !ReferenceEquals(_codePanelView, cpv):
                        RegisterCodePanelView(cpv);
                        break;
                    case LayersView lv when !ReferenceEquals(_layersView, lv):
                        RegisterLayersView(lv);
                        break;
                    case PropertiesView pv when !ReferenceEquals(_propertiesView, pv):
                        RegisterPropertiesView(pv);
                        break;
                }
            }
        }

        if (_assetBrowserView is not null && !ReferenceEquals(_assetBrowserView.DataContext, vm))
            _assetBrowserView.DataContext = vm;
        if (_canvasView is not null)
        {
            if (!ReferenceEquals(_canvasView.DataContext, vm))
                _canvasView.DataContext = vm;
            if (_canvasView.FindControl<GumpCanvasControl>("GumpCanvas") is { } canvasCtrl)
            {
                if (!ReferenceEquals(canvasCtrl.DataContext, vm.Canvas))
                    canvasCtrl.DataContext = vm.Canvas;
                canvasCtrl.InvalidateVisual();
            }
        }
        if (_codePanelView is not null && !ReferenceEquals(_codePanelView.DataContext, vm))
            _codePanelView.DataContext = vm;
        if (_layersView is not null && !ReferenceEquals(_layersView.DataContext, vm))
            _layersView.DataContext = vm;
        if (_propertiesView is not null && !ReferenceEquals(_propertiesView.DataContext, vm))
            _propertiesView.DataContext = vm;
    }

    private static void PropagateDockContext(IDockable dockable, MainWindowViewModel vm)
    {
        dockable.Context = vm;
        if (dockable is IDock dock && dock.VisibleDockables is not null)
        {
            foreach (var child in dock.VisibleDockables)
                PropagateDockContext(child, vm);
        }
    }

    internal void RegisterAssetBrowserView(AssetBrowserView view)
    {
        _assetBrowserView = view;
        if (DataContext is MainWindowViewModel vm && !ReferenceEquals(view.DataContext, vm))
            view.DataContext = vm;

        if (view.FindControl<TextBox>("TagSearchBox") is { } searchBox)
        {
            searchBox.KeyDown -= TagSearchBox_KeyDown;
            searchBox.KeyDown += TagSearchBox_KeyDown;
        }
        RebuildFilterTagBadges();
    }

    internal void RegisterCanvasView(CanvasView view)
    {
        _canvasView = view;
        if (DataContext is MainWindowViewModel vm)
        {
            if (!ReferenceEquals(view.DataContext, vm))
                view.DataContext = vm;
            if (view.FindControl<GumpCanvasControl>("GumpCanvas") is { } canvasCtrl)
            {
                if (!ReferenceEquals(canvasCtrl.DataContext, vm.Canvas))
                    canvasCtrl.DataContext = vm.Canvas;
                canvasCtrl.InvalidateVisual();
            }
        }
    }

    internal void RegisterCodePanelView(CodePanelView view)
    {
        _codePanelView = view;
        if (DataContext is MainWindowViewModel vm)
            view.DataContext = vm;

        InitializeCodeEditor();
        RefreshScriptTemplateFilterOptions();
        if (DataContext is MainWindowViewModel mainVm && mainVm.IndexedScripts.Count > 0)
            SyncIndexedScriptsFromViewModel();
    }

    internal void RegisterLayersView(LayersView view)
    {
        _layersView = view;
        if (DataContext is MainWindowViewModel vm)
            view.DataContext = vm;
    }

    internal void RegisterPropertiesView(PropertiesView view)
    {
        _propertiesView = view;
        if (DataContext is MainWindowViewModel vm)
            view.DataContext = vm;
    }

    /// <summary>
    /// Wire up named Tags menu items and other named controls to their handlers.
    /// </summary>
    private void WireTagsMenuHandlers()
    {
        // Tags menu
        if (this.FindControl<MenuItem>("OpenTagManagerMenuItem") is { } tagMgr)
            tagMgr.Click += OpenTagManager_Click;
        if (this.FindControl<MenuItem>("BulkAddTagMenuItem") is { } bulkAdd)
            bulkAdd.Click += BulkAddTagMenu_Click;
        if (this.FindControl<MenuItem>("BulkRemoveTagMenuItem") is { } bulkRemove)
            bulkRemove.Click += BulkRemoveTagMenu_Click;
        if (this.FindControl<MenuItem>("RunAutoTaggerMenuItem2") is { } autoTag2)
            autoTag2.Click += RunAutoTagger_Click;
        if (this.FindControl<MenuItem>("OpenTagRulesMenuItem") is { } tagRules)
            tagRules.Click += OpenTagRules_Click;

        // Tag search box — Enter key adds the typed tag or first matching tag as a filter
        if (AssetBrowser?.FindControl<TextBox>("TagSearchBox") is { } searchBox)
        {
            searchBox.KeyDown -= TagSearchBox_KeyDown;
            searchBox.KeyDown += TagSearchBox_KeyDown;
        }

        SubscribeViewModelEvents();
        RebuildCollectionsMenu();
    }

    private void SubscribeViewModelEvents()
    {
        if (_vmEventsSubscribed || DataContext is not MainWindowViewModel vm) return;
        _vmEventsSubscribed = true;

        vm.AssetBrowser.FilterTags.CollectionChanged += (_, _) => RebuildFilterTagBadges();
        vm.IndexedScriptsUpdated += () =>
            Avalonia.Threading.Dispatcher.UIThread.Post(SyncIndexedScriptsFromViewModel);
        vm.TemplateLibrary.TemplatesChanged += () =>
            Avalonia.Threading.Dispatcher.UIThread.Post(RefreshScriptTemplateFilterOptions);
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainWindowViewModel.ActiveProfile))
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    RebuildCollectionsMenu();
                    RefreshMetadataPanel();
                });
            }
        };

        RefreshScriptTemplateFilterOptions();
        if (vm.IndexedScripts.Count > 0)
            SyncIndexedScriptsFromViewModel();
    }

    private void RebuildCollectionsMenu()
    {
        var menu = this.FindControl<MenuItem>("AddSelectedToCollectionMenuItem");
        if (menu is null) return;

        var items = new List<MenuItem>();
        if (DataContext is MainWindowViewModel vm && vm.ActiveProfile is not null && vm.ActiveProfile.Collections.Count > 0)
        {
            foreach (var col in vm.ActiveProfile.Collections)
            {
                var capturedId = col.Id;
                var capturedName = col.Name;
                var mi = new MenuItem { Header = $"📁 {col.Name} ({col.AssetIds.Count})" };
                mi.Click += (_, _) =>
                {
                    if (vm.AssetBrowser.SelectedThumbnails.Count == 0)
                    {
                        vm.StatusMessage = "⚠ Select one or more assets in Asset Browser first";
                        return;
                    }
                    vm.AssetBrowser.BulkAddToCollectionCommand.Execute(capturedId);
                    vm.StatusMessage = $"✅ Added {vm.AssetBrowser.SelectedThumbnails.Count} asset(s) to '{capturedName}'";
                    RebuildCollectionsMenu();
                    RefreshMetadataPanel();
                };
                items.Add(mi);
            }
        }
        else
        {
            items.Add(new MenuItem { Header = "(open Tag & Collection Manager to create collections)", IsEnabled = false });
        }

        menu.ItemsSource = null;
        menu.Items.Clear();
        foreach (var mi in items)
            menu.Items.Add(mi);
    }

    /// <summary>
    /// When Enter is pressed in the tag search box, add the first matching tag as a filter.
    /// </summary>
    internal void TagSearchBox_KeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key != Avalonia.Input.Key.Enter) return;
        if (DataContext is not MainWindowViewModel vm) return;

        var search = vm.AssetBrowser.TagSearchText.Trim();
        if (string.IsNullOrEmpty(search)) return;

        // Find exact match first, then partial
        var match = vm.AssetBrowser.AvailableTagsFiltered
            .FirstOrDefault(t => t.Equals(search, StringComparison.OrdinalIgnoreCase))
            ?? vm.AssetBrowser.AvailableTagsFiltered.FirstOrDefault();

        if (match is not null)
        {
            vm.AssetBrowser.AddFilterTagCommand.Execute(match);
        }
        else
        {
            // Add as a custom filter tag even if not in available tags
            vm.AssetBrowser.AddFilterTagCommand.Execute(search);
        }
        e.Handled = true;
    }

    /// <summary>
    /// Rebuilds the active filter tag badges in the FilterTagBadgesPanel.
    /// </summary>
    private void RebuildFilterTagBadges()
    {
        var panel = AssetBrowser?.FindControl<WrapPanel>("FilterTagBadgesPanel");
        if (panel is null) return;

        panel.Children.Clear();

        if (DataContext is not MainWindowViewModel vm) return;

        foreach (var tag in vm.AssetBrowser.FilterTags.ToList())
        {
            var textBlock = new TextBlock
            {
                Text = tag,
                Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#aad6a5")),
                FontSize = 9,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            };

            var removeBtn = new Button
            {
                Content = "✕",
                FontSize = 7,
                Padding = new Thickness(2, 0),
                Margin = new Thickness(2, 0, 0, 0),
                Background = Avalonia.Media.Brushes.Transparent,
                Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#f66")),
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                MinWidth = 0, MinHeight = 0
            };
            var capturedTag = tag;
            removeBtn.Click += (_, _) => vm.AssetBrowser.RemoveFilterTagCommand.Execute(capturedTag);

            var stack = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 1 };
            stack.Children.Add(textBlock);
            stack.Children.Add(removeBtn);

            panel.Children.Add(new Border
            {
                Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#1a3a2a")),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(4, 1),
                Margin = new Thickness(1),
                Child = stack
            });
        }
    }

    private void InitializeCodeEditor()
    {
        var editor = CodePanel?.FindControl<TextEditor>("ServUoEditor");
        if (editor is null || ReferenceEquals(_initializedEditor, editor)) return;
        _initializedEditor = editor;

        // Initialize TextMate with Dark+ theme
        RegistryOptions? registryOptions = null;
        string? csharpScopeName = null;

        try
        {
            registryOptions = new RegistryOptions(ThemeName.DarkPlus);
            _textMateInstallation = editor.InstallTextMate(registryOptions);

            var csharpLanguage = registryOptions.GetLanguageByExtension(".cs");
            if (csharpLanguage is not null)
            {
                csharpScopeName = registryOptions.GetScopeByLanguageId(csharpLanguage.Id);
                _textMateInstallation.SetGrammar(csharpScopeName);
            }
        }
        catch
        {
            // TextMate setup failed — editor still works, just no highlighting
        }

        // Style the ServUO editor
        StyleEditor(editor);

        // Initialize read-only editors with highlighting
        var readOnlyEditors = new (string Name, string Property)[]
        {
            ("RunUoEditor", nameof(MainWindowViewModel.RunUoCode)),
            ("ModernUoEditor", nameof(MainWindowViewModel.ModernUoCode)),
            ("SphereEditor", nameof(MainWindowViewModel.SphereCode)),
            ("ClassicAssistEditor", nameof(MainWindowViewModel.ClassicAssistCode)),
        };

        foreach (var (name, property) in readOnlyEditors)
        {
            var roEditor = CodePanel?.FindControl<TextEditor>(name);
            if (roEditor is null) continue;

            // Apply TextMate highlighting
            if (registryOptions is not null && csharpScopeName is not null)
            {
                try
                {
                    var tm = roEditor.InstallTextMate(registryOptions);
                    tm.SetGrammar(csharpScopeName);
                }
                catch { /* non-critical */ }
            }

            StyleEditor(roEditor);
        }

        // Sync ViewModel → Editors when code properties change
        if (DataContext is MainWindowViewModel vm)
        {
            // Initial sync for ServUO & read-only tabs
            _isUpdatingEditor = true;
            editor.Text = vm.GeneratedCode ?? string.Empty;
            foreach (var (name, property) in readOnlyEditors)
            {
                var roEditor = CodePanel?.FindControl<TextEditor>(name);
                if (roEditor is not null)
                {
                    var value = typeof(MainWindowViewModel).GetProperty(property)?.GetValue(vm) as string;
                    roEditor.Text = value ?? string.Empty;
                }
            }
            _isUpdatingEditor = false;

            if (!_vmCodeSubscribed)
            {
                _vmCodeSubscribed = true;
                // Listen for ViewModel code changes
                vm.PropertyChanged += (_, args) =>
                {
                    if (_isUpdatingEditor) return;
                    _isUpdatingEditor = true;

                    var activeServUoEditor = CodePanel?.FindControl<TextEditor>("ServUoEditor");
                    if (args.PropertyName == nameof(vm.GeneratedCode) && activeServUoEditor is not null)
                        activeServUoEditor.Text = vm.GeneratedCode ?? string.Empty;

                    if (args.PropertyName == nameof(vm.SelectedPlayerContext))
                    {
                        var scriptList = CodePanel?.FindControl<ListBox>("ScriptFileList");
                        if (scriptList is not null && scriptList.SelectedIndex >= 0)
                        {
                            ScriptFile_SelectionChanged(scriptList, null!);
                        }
                    }

                    // Sync read-only editors
                    foreach (var (name, property) in readOnlyEditors)
                    {
                        if (args.PropertyName == property)
                        {
                            var roEditor = CodePanel?.FindControl<TextEditor>(name);
                            if (roEditor is not null)
                            {
                                var value = typeof(MainWindowViewModel).GetProperty(property)?.GetValue(vm) as string;
                                roEditor.Text = value ?? string.Empty;
                            }
                        }
                    }

                    _isUpdatingEditor = false;
                };
            }

            // Listen for ServUO editor text changes → ViewModel (editable)
            editor.TextChanged += (_, _) =>
            {
                if (!_isUpdatingEditor)
                {
                    _isUpdatingEditor = true;
                    vm.GeneratedCode = editor.Text;
                    _isUpdatingEditor = false;
                }
            };
        }
    }

    private static void StyleEditor(TextEditor editor)
    {
        editor.Foreground = Avalonia.Media.Brushes.White;
        editor.LineNumbersForeground = new Avalonia.Media.SolidColorBrush(
            Avalonia.Media.Color.Parse("#555"));
    }

    /// <summary>
    /// Double-click on Asset Browser thumbnail places the gump on the canvas.
    /// </summary>
    internal void AssetBrowser_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && vm.AssetBrowser.SelectedThumbnail is not null)
        {
            vm.AddGumpFromAsset(vm.AssetBrowser.SelectedThumbnail);
        }
    }

    /// <summary>
    /// Copy the generated code to the system clipboard.
    /// </summary>
    internal async void CopyCode_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && !string.IsNullOrEmpty(vm.GeneratedCode))
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
                await clipboard.SetTextAsync(vm.GeneratedCode);
        }
    }

    // ── Asset Metadata Management ──────────────────────────────

    /// <summary>
    /// Save display name when the text box loses focus.
    /// </summary>
    internal void AssetDisplayName_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && sender is TextBox tb)
        {
            vm.AssetBrowser.SetDisplayNameCommand.Execute(tb.Text ?? string.Empty);
        }
    }

    /// <summary>
    /// Add a user tag to the currently selected asset, then refresh the metadata panel.
    /// </summary>
    internal void AddTag_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        var input = AssetBrowser?.FindControl<TextBox>("NewTagInput");
        if (input is null || string.IsNullOrWhiteSpace(input.Text)) return;

        vm.AssetBrowser.AddTagCommand.Execute(input.Text);
        input.Text = string.Empty;
        RefreshMetadataPanel();
    }

    /// <summary>
    /// Create a new collection.
    /// </summary>
    internal void CreateCollection_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        var input = AssetBrowser?.FindControl<TextBox>("NewCollectionInput");
        if (input is null || string.IsNullOrWhiteSpace(input.Text)) return;

        vm.AssetBrowser.CreateCollectionCommand.Execute(input.Text);
        input.Text = string.Empty;
        RebuildCollectionsMenu();
        RefreshMetadataPanel();
    }

    // ── Metadata Panel Rendering ──────────────────────────────

    /// <summary>
    /// Rebuilds the tag badges and collection checkboxes for the selected asset.
    /// Called whenever the selection changes or tags/collections are modified.
    /// </summary>
    internal void RefreshMetadataPanel()
    {
        var tagPanel = AssetBrowser?.FindControl<WrapPanel>("TagBadgesPanel");
        var colPanel = AssetBrowser?.FindControl<StackPanel>("CollectionCheckboxPanel");
        if (tagPanel is null || colPanel is null) return;

        tagPanel.Children.Clear();
        colPanel.Children.Clear();

        if (DataContext is not MainWindowViewModel vm) return;
        if (vm.AssetBrowser.SelectedThumbnail is null || vm.ActiveProfile is null) return;

        var gumpId = vm.AssetBrowser.SelectedThumbnail.GumpId;
        vm.ActiveProfile.AssetMetadata.TryGetValue(gumpId, out var meta);

        // ── Build tag badges ──
        if (meta is not null)
        {
            // User tags (green badges)
            foreach (var tag in meta.Tags.ToList())
            {
                var badge = CreateTagBadge(vm, tag, isAutoTag: false);
                tagPanel.Children.Add(badge);
            }
            // Auto-tags (blue badges)
            foreach (var tag in meta.AutoTags.ToList())
            {
                var badge = CreateTagBadge(vm, tag, isAutoTag: true);
                tagPanel.Children.Add(badge);
            }
        }

        if (tagPanel.Children.Count == 0)
        {
            tagPanel.Children.Add(new TextBlock
            {
                Text = "(no tags)",
                Foreground = Avalonia.Media.Brushes.Gray,
                FontSize = 9
            });
        }

        // ── Build collection checkboxes ──
        foreach (var col in vm.ActiveProfile.Collections)
        {
            var isInCollection = col.AssetIds.Contains(gumpId);
            var cb = new CheckBox
            {
                Content = $"{col.Name} ({col.AssetIds.Count})",
                FontSize = 10,
                Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#a5c8d6")),
                IsChecked = isInCollection,
                Tag = col.Id
            };
            cb.Click += (s, _) =>
            {
                if (s is not CheckBox checkbox || checkbox.Tag is not string collectionId) return;
                if (vm.AssetBrowser.SelectedThumbnail is null) return;

                if (checkbox.IsChecked == true)
                    vm.AssetBrowser.AddToCollectionCommand.Execute(collectionId);
                else
                    vm.AssetBrowser.RemoveFromCollectionCommand.Execute(collectionId);

                // Also update the collection memberships in meta
                if (vm.ActiveProfile.AssetMetadata.TryGetValue(vm.AssetBrowser.SelectedThumbnail.GumpId, out var m))
                {
                    if (checkbox.IsChecked == true && !m.CollectionIds.Contains(collectionId))
                        m.CollectionIds.Add(collectionId);
                    else
                        m.CollectionIds.Remove(collectionId);
                }
            };
            colPanel.Children.Add(cb);
        }

        if (colPanel.Children.Count == 0)
        {
            colPanel.Children.Add(new TextBlock
            {
                Text = "(no collections — create one below or in Tags → Manager)",
                Foreground = Avalonia.Media.Brushes.Gray,
                FontSize = 9
            });
        }
    }

    /// <summary>
    /// Creates a tag badge with clickable text (filter) and ✕ button (remove).
    /// </summary>
    private Border CreateTagBadge(MainWindowViewModel vm, string tag, bool isAutoTag)
    {
        var bgColor = isAutoTag ? "#1a2a3a" : "#1a3a2a";
        var fgColor = isAutoTag ? "#a5c8d6" : "#aad6a5";
        var label = isAutoTag ? $"{tag} ⚙" : tag;

        var textBlock = new TextBlock
        {
            Text = label,
            Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(fgColor)),
            FontSize = 9,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        textBlock.PointerPressed += (_, args) =>
        {
            vm.AssetBrowser.AddFilterTagCommand.Execute(tag);
            args.Handled = true;
        };
        ToolTip.SetTip(textBlock, "Click to filter by this tag");

        var removeBtn = new Button
        {
            Content = "✕",
            FontSize = 8,
            Padding = new Thickness(2, 0),
            Margin = new Thickness(2, 0, 0, 0),
            Background = Avalonia.Media.Brushes.Transparent,
            Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#f66")),
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            MinWidth = 0, MinHeight = 0
        };
        ToolTip.SetTip(removeBtn, isAutoTag ? "Remove auto-tag (permanent)" : "Remove tag");
        removeBtn.Click += (_, _) =>
        {
            if (isAutoTag)
                vm.AssetBrowser.RemoveAutoTagCommand.Execute(tag);
            else
                vm.AssetBrowser.RemoveTagCommand.Execute(tag);
            RefreshMetadataPanel();
        };

        var stack = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 1 };
        stack.Children.Add(textBlock);
        stack.Children.Add(removeBtn);

        return new Border
        {
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(bgColor)),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4, 1),
            Margin = new Thickness(1),
            Child = stack
        };
    }

    /// <summary>
    /// Clicking an element in the Layers panel selects it on the canvas.
    /// </summary>
    internal void LayerElement_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && sender is ListBox lb && lb.SelectedItem is GumpElement el)
        {
            vm.Selection.Select(el);
        }
    }

    // ── Asset Browser Drag-and-Drop (pointer-based) ─────────────

    /// <summary>
    /// Track pointer press on asset thumbnail to start drag.
    /// </summary>
    internal void AssetThumbnail_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Border border && border.DataContext is AssetThumbnail thumb)
        {
            _draggedThumbnail = thumb;
            _assetDragStart = e.GetPosition(this);
            _isAssetDragging = false;
        }
    }

    /// <summary>
    /// Detect drag threshold and show visual feedback.
    /// </summary>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (_draggedThumbnail is not null && !_isAssetDragging)
        {
            var pos = e.GetPosition(this);
            var delta = pos - _assetDragStart;
            if (Math.Abs(delta.X) > 5 || Math.Abs(delta.Y) > 5)
            {
                _isAssetDragging = true;
                Cursor = new Cursor(StandardCursorType.DragCopy);
            }
        }
    }

    /// <summary>
    /// Drop asset on release if drag was active.
    /// </summary>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (_isAssetDragging && _draggedThumbnail is not null && DataContext is MainWindowViewModel vm)
        {
            var canvas = CanvasView?.FindControl<GumpCanvasControl>("GumpCanvas");
            if (canvas is not null)
            {
                var pos = e.GetPosition(canvas);

                // Check if pointer is over the canvas
                if (pos.X >= 0 && pos.Y >= 0 && pos.X <= canvas.Bounds.Width && pos.Y <= canvas.Bounds.Height)
                {
                    var zoom = vm.Canvas.Zoom;
                    var bounds = canvas.Bounds;
                    double offsetX = (bounds.Width - vm.Document.CanvasWidth * zoom) / 2 + vm.Canvas.PanX;
                    double offsetY = (bounds.Height - vm.Document.CanvasHeight * zoom) / 2 + vm.Canvas.PanY;

                    int canvasX = (int)((pos.X - offsetX) / zoom);
                    int canvasY = (int)((pos.Y - offsetY) / zoom);

                    // Clamp to canvas bounds
                    canvasX = Math.Max(0, Math.Min(canvasX, vm.Document.CanvasWidth - _draggedThumbnail.Width));
                    canvasY = Math.Max(0, Math.Min(canvasY, vm.Document.CanvasHeight - _draggedThumbnail.Height));

                    vm.AddGumpFromAssetAtPosition(_draggedThumbnail, canvasX, canvasY);
                }
            }
        }

        _draggedThumbnail = null;
        _isAssetDragging = false;
        Cursor = Cursor.Default;
    }

    // ── Keyboard Shortcuts ──────────────────────────────────────

    /// <summary>
    /// Global keyboard shortcuts.
    /// </summary>
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        // F-key shortcuts work even when TextBox is focused
        switch (e.Key)
        {
            case Key.F1:
                Help_Click(sender, e);
                e.Handled = true;
                return;
            case Key.F5:
                _ = ExportCanvasAsPng(vm);
                e.Handled = true;
                return;
            case Key.F6:
                vm.ExportToMulCommand.Execute(null);
                e.Handled = true;
                return;
        }

        // Don't process other shortcuts if a TextBox or TextEditor is focused
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (focused is TextBox || focused is AvaloniaEdit.TextEditor)
            return;

        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        switch (e.Key)
        {
            // Delete key
            case Key.Delete:
                vm.DeleteSelectedCommand.Execute(null);
                e.Handled = true;
                break;

            // Ctrl+Z/Y — Undo/Redo
            case Key.Z when ctrl:
                vm.UndoCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Y when ctrl:
                vm.RedoCommand.Execute(null);
                e.Handled = true;
                break;

            // Ctrl+C/X/V/D — Clipboard
            case Key.C when ctrl:
                vm.CopySelectedCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.X when ctrl:
                vm.CutSelectedCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.V when ctrl:
                vm.PasteElementsCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.D when ctrl:
                vm.DuplicateSelectedCommand.Execute(null);
                e.Handled = true;
                break;

            // Ctrl+A — Select All
            case Key.A when ctrl:
                vm.SelectAllCommand.Execute(null);
                e.Handled = true;
                break;

            // Ctrl+G / Ctrl+Shift+G — Group/Ungroup
            case Key.G when ctrl && shift:
                vm.UngroupSelectedCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.G when ctrl:
                vm.GroupSelectedCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    // ── Export ───────────────────────────────────────────────────

    /// <summary>
    /// Export the current canvas as a PNG screenshot.
    /// </summary>
    private async Task ExportCanvasAsPng(MainWindowViewModel vm)
    {
        var storageProvider = StorageProvider;
        var file = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Canvas as PNG",
            DefaultExtension = "png",
            FileTypeChoices =
            [
                new FilePickerFileType("PNG Image") { Patterns = ["*.png"] }
            ],
            SuggestedFileName = $"{vm.Document.GumpClassName}_export"
        });

        if (file is null) return;

        // Find the canvas control and render it
        var canvas = CanvasView?.FindControl<GumpCanvasControl>("GumpCanvas");
        if (canvas is null) return;

        // Render the control to a bitmap
        var pixelSize = new PixelSize(
            Math.Max((int)canvas.Bounds.Width, 1),
            Math.Max((int)canvas.Bounds.Height, 1));
        var renderTarget = new RenderTargetBitmap(pixelSize, new Vector(96, 96));
        renderTarget.Render(canvas);

        // Save to file
        await using var stream = await file.OpenWriteAsync();
        renderTarget.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private void ExportPng_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            _ = ExportCanvasAsPng(vm);
    }

    private void Exit_Click(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private void About_Click(object? sender, RoutedEventArgs e)
    {
        var about = new AboutWindow();
        about.ShowDialog(this);
    }

    private void Help_Click(object? sender, RoutedEventArgs e)
    {
        var help = new HelpWindow();
        help.ShowDialog(this);
    }

    // ── Profile & Tagging Tools ────────────────────────────────

    /// <summary>
    /// Open the full Shard Profile &amp; Directories Manager dialog.
    /// </summary>
    internal async void OpenProfileManager_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var win = new ProfileManagerWindow(vm);
        await win.ShowDialog<bool>(this);
        RebuildCollectionsMenu();
        RefreshMetadataPanel();
    }

    /// <summary>
    /// Export the currently selected Code Panel tab to a script file (.cs / .scp / .py).
    /// </summary>
    internal async void ExportCode_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        var tabs = CodePanel?.FindControl<TabControl>("CodeTabs");
        int tabIdx = tabs?.SelectedIndex ?? 0;

        var (code, ext, label) = tabIdx switch
        {
            1 => (vm.RunUoCode, "cs", "RunUO C# Script"),
            2 => (vm.ModernUoCode, "cs", "ModernUO C# Script"),
            3 => (vm.SphereCode, "scp", "Sphere Script"),
            4 => (vm.ClassicAssistCode, "py", "ClassicAssist Python Script"),
            _ => (vm.GeneratedCode, "cs", "ServUO C# Script")
        };

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = $"Export {label}",
            DefaultExtension = ext,
            SuggestedFileName = vm.Document.GumpClassName,
            FileTypeChoices = [new FilePickerFileType(label) { Patterns = [$"*.{ext}"] }]
        });
        if (file is null) return;

        await File.WriteAllTextAsync(file.Path.LocalPath, code ?? string.Empty);
        vm.StatusMessage = $"✅ Exported {label} → {Path.GetFileName(file.Path.LocalPath)}";
    }

    /// <summary>
    /// Run gump validation and switch the Code Panel to the Problems tab.
    /// </summary>
    internal void RunValidation_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        vm.RegenerateCode();
        var tabs = CodePanel?.FindControl<TabControl>("CodeTabs");
        if (tabs is not null && tabs.ItemCount > 5)
            tabs.SelectedIndex = 5; // Problems tab
        vm.StatusMessage = vm.ProblemCount == 0
            ? "✅ Validation passed — 0 problems found"
            : $"⚠ Validation found {vm.ProblemCount} problem(s) ({vm.ErrorCount} errors, {vm.WarningCount} warnings)";
    }

    /// <summary>
    /// Restores the default docked layout if panels were rearranged or resized.
    /// </summary>
    internal void ResetLayout_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var dock = this.FindControl<Dock.Avalonia.Controls.DockControl>("MainDockControl");
        if (dock?.Layout is not null && dock.Factory is not null)
        {
            dock.Factory.InitLayout(dock.Layout);
            PushDataContextToDockedViews();
            vm.StatusMessage = "✅ Window layout reset";
        }
    }

    /// <summary>
    /// Save the active shard profile to disk.
    /// </summary>
    private async void SaveProfile_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (vm.ActiveProfile is null)
        {
            OpenProfileManager_Click(sender, e);
            return;
        }
        await GumpForge.Core.Serialization.ProfileSerializer.SaveAsync(vm.ActiveProfile);
        vm.StatusMessage = $"✅ Profile saved: {vm.ActiveProfile.ProfileName}";
    }

    /// <summary>
    /// Re-run the auto-tagger on all loaded assets.
    /// </summary>
    private void RunAutoTagger_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && vm.ActiveProfile is not null)
        {
            GumpForge.App.Services.AutoTagger.TagAssets(vm.ActiveProfile, vm.ClientDataPath);
            vm.StatusMessage = $"✅ Auto-tagged {vm.ActiveProfile.AssetMetadata.Count} assets";
        }
    }

    /// <summary>
    /// Bulk add a tag to ALL selected assets (multi-select).
    /// </summary>
    internal void BulkAddTag_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        var input = AssetBrowser?.FindControl<TextBox>("NewTagInput");
        if (input is null || string.IsNullOrWhiteSpace(input.Text)) return;

        vm.AssetBrowser.BulkAddTagCommand.Execute(input.Text);
        input.Text = string.Empty;
        vm.StatusMessage = $"✅ Tag added to {vm.AssetBrowser.SelectedThumbnails.Count} assets";
        RefreshMetadataPanel();
    }

    // ── Multi-Select Sync ─────────────────────────────────

    /// <summary>
    /// Sync the SelectedThumbnails collection when multi-selection changes.
    /// </summary>
    internal void AssetBrowser_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (sender is not ListBox lb) return;

        vm.AssetBrowser.SelectedThumbnails.Clear();
        if (lb.SelectedItems is not null)
        {
            foreach (var item in lb.SelectedItems)
            {
                if (item is AssetThumbnail thumb)
                    vm.AssetBrowser.SelectedThumbnails.Add(thumb);
            }
        }

        // Update count label
        var countLabel = AssetBrowser?.FindControl<TextBlock>("SelectedCountLabel");
        if (countLabel is not null)
        {
            var count = vm.AssetBrowser.SelectedThumbnails.Count;
            countLabel.Text = count > 1 ? $"({count} selected)" : "";
        }

        // Refresh tag badges and collection checkboxes for the newly selected asset
        RefreshMetadataPanel();
    }

    // ── Tag & Collection Manager Window ───────────────────

    /// <summary>
    /// Open the Tag & Collection Manager modal window.
    /// </summary>
    private async void OpenTagManager_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (vm.ActiveProfile is null)
        {
            vm.StatusMessage = "⚠ Open File → Shard Profile & Folders to create or load a profile first.";
            OpenProfileManager_Click(sender, e);
            return;
        }

        var win = new TagCollectionWindow();
        win.Initialize(vm.ActiveProfile, vm);
        await win.ShowDialog(this);
        RebuildCollectionsMenu();
        RefreshMetadataPanel();
    }

    /// <summary>
    /// Open the Tag & Collection Manager on the Rules tab.
    /// </summary>
    private async void OpenTagRules_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (vm.ActiveProfile is null)
        {
            vm.StatusMessage = "⚠ Open File → Shard Profile & Folders to create or load a profile first.";
            OpenProfileManager_Click(sender, e);
            return;
        }

        var win = new TagCollectionWindow();
        win.Initialize(vm.ActiveProfile, vm, openTab: 0);
        await win.ShowDialog(this);
        RebuildCollectionsMenu();
        RefreshMetadataPanel();
    }

    /// <summary>
    /// Prompt for a tag name and bulk-add to selected assets.
    /// </summary>
    private async void BulkAddTagMenu_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || vm.ActiveProfile is null) return;
        if (vm.AssetBrowser.SelectedThumbnails.Count == 0)
        {
            vm.StatusMessage = "⚠️ Select assets first";
            return;
        }

        var dialog = new Window
        {
            Title = "Add Tag to Selected",
            Width = 350, Height = 140,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Avalonia.Media.Brushes.Black
        };

        var input = new TextBox { PlaceholderText = "Tag name...", Margin = new Thickness(16) };
        var btn = new Button { Content = "Add Tag", Margin = new Thickness(16, 0) };
        var stack = new StackPanel { Margin = new Thickness(8) };
        stack.Children.Add(new TextBlock { Text = $"Add tag to {vm.AssetBrowser.SelectedThumbnails.Count} asset(s):", Foreground = Avalonia.Media.Brushes.White, Margin = new Thickness(16, 16, 16, 4) });
        stack.Children.Add(input);
        stack.Children.Add(btn);
        dialog.Content = stack;

        string? tagName = null;
        btn.Click += (_, _) => { tagName = input.Text; dialog.Close(); };
        await dialog.ShowDialog(this);

        if (!string.IsNullOrWhiteSpace(tagName))
        {
            vm.AssetBrowser.BulkAddTagCommand.Execute(tagName);
            vm.StatusMessage = $"✅ Tag \"{tagName}\" added to {vm.AssetBrowser.SelectedThumbnails.Count} assets";
        }
    }

    /// <summary>
    /// Prompt for a tag name and bulk-remove from selected assets.
    /// </summary>
    private async void BulkRemoveTagMenu_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || vm.ActiveProfile is null) return;
        if (vm.AssetBrowser.SelectedThumbnails.Count == 0)
        {
            vm.StatusMessage = "⚠️ Select assets first";
            return;
        }

        var dialog = new Window
        {
            Title = "Remove Tag from Selected",
            Width = 350, Height = 140,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Avalonia.Media.Brushes.Black
        };

        var input = new TextBox { PlaceholderText = "Tag name...", Margin = new Thickness(16) };
        var btn = new Button { Content = "Remove Tag", Margin = new Thickness(16, 0) };
        var stack = new StackPanel { Margin = new Thickness(8) };
        stack.Children.Add(new TextBlock { Text = $"Remove tag from {vm.AssetBrowser.SelectedThumbnails.Count} asset(s):", Foreground = Avalonia.Media.Brushes.White, Margin = new Thickness(16, 16, 16, 4) });
        stack.Children.Add(input);
        stack.Children.Add(btn);
        dialog.Content = stack;

        string? tagName = null;
        btn.Click += (_, _) => { tagName = input.Text; dialog.Close(); };
        await dialog.ShowDialog(this);

        if (!string.IsNullOrWhiteSpace(tagName))
        {
            vm.AssetBrowser.BulkRemoveTagCommand.Execute(tagName);
            vm.StatusMessage = $"✅ Tag \"{tagName}\" removed from {vm.AssetBrowser.SelectedThumbnails.Count} assets";
        }
    }

    // ── Script Analyzer ──────────────────────────────────────

    private List<GumpForge.ScriptAnalysis.IndexedScript> _indexedScripts = [];
    private List<GumpForge.ScriptAnalysis.IndexedScript> _filteredScripts = [];
    private GumpForge.ScriptAnalysis.RoslynGumpAnalyzer _gumpAnalyzer = new();

    private void SyncIndexedScriptsFromViewModel()
    {
        if (DataContext is not MainWindowViewModel vm) return;
        _indexedScripts = vm.IndexedScripts.ToList();

        var statusLabel = CodePanel?.FindControl<TextBlock>("ScriptScanStatus");
        if (statusLabel is not null && !string.IsNullOrEmpty(vm.ServerScriptsPath))
            statusLabel.Text = $"✅ Found {_indexedScripts.Count} gump scripts in {Path.GetFileName(vm.ServerScriptsPath)}";

        var badge = CodePanel?.FindControl<Border>("ScriptCountBadge");
        var label = CodePanel?.FindControl<TextBlock>("ScriptCountLabel");
        if (badge is not null && label is not null)
        {
            badge.IsVisible = _indexedScripts.Count > 0;
            label.Text = _indexedScripts.Count.ToString();
        }

        RefreshScriptTemplateFilterOptions();
        FilterScripts();
    }

    private void RefreshScriptTemplateFilterOptions()
    {
        var combo = CodePanel?.FindControl<ComboBox>("ScriptTemplateFilterCombo");
        if (combo is null || DataContext is not MainWindowViewModel vm) return;

        var previous = combo.SelectedItem?.ToString();
        var options = new List<string> { "All Templates", "Any Applied Template" };
        foreach (var t in vm.CustomTemplates)
            options.Add($"Template: {t.Id}");
        combo.ItemsSource = options;

        int idx = previous is not null ? options.IndexOf(previous) : 0;
        combo.SelectedIndex = idx >= 0 ? idx : 0;
    }

    /// <summary>
    /// Opens a folder picker for the server's Scripts directory and scans for gump scripts.
    /// </summary>
    internal async void OpenScriptsFolder_Click(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Server Scripts Folder",
            AllowMultiple = false
        });

        if (folders.Count == 0) return;

        var path = folders[0].Path.LocalPath;
        var statusLabel = CodePanel?.FindControl<TextBlock>("ScriptScanStatus");

        if (statusLabel is not null) statusLabel.Text = "Scanning...";

        var progress = new Progress<(int scanned, int found)>(p =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (statusLabel is not null)
                    statusLabel.Text = $"Scanned {p.scanned} files, found {p.found} gump scripts...";
            });
        });

        if (DataContext is MainWindowViewModel vm)
        {
            // Switch to the Script Analyzer tab so the user sees scan progress and results immediately
            var tabs = CodePanel?.FindControl<TabControl>("CodeTabs");
            if (tabs is not null && tabs.ItemCount > 6)
                tabs.SelectedIndex = 6;

            await vm.IndexServerScriptsAsync(path, progress);

            // Reset query text when opening a new folder to start fresh
            var searchTextBox = CodePanel?.FindControl<TextBox>("ScriptSearchTextBox");
            if (searchTextBox is not null)
                searchTextBox.Text = string.Empty;

            SyncIndexedScriptsFromViewModel();
        }
    }

    /// <summary>
    /// When a script file is selected, run Roslyn analysis and display the results.
    /// </summary>
    internal void ScriptFile_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox lb) return;

        var header = CodePanel?.FindControl<TextBlock>("ScriptAnalysisHeader");
        var panel = CodePanel?.FindControl<StackPanel>("ScriptAnalysisPanel");

        if (lb.SelectedIndex < 0 || lb.SelectedIndex >= _filteredScripts.Count)
        {
            if (header is not null) header.Text = "Select a script to analyze";
            if (panel is not null) panel.Children.Clear();
            return;
        }

        var script = _filteredScripts[lb.SelectedIndex];

        if (header is null || panel is null) return;

        header.Text = $"Analyzing: {script.FileName}";
        panel.Children.Clear();

        try
        {
            var gumps = _gumpAnalyzer.AnalyzeFile(script.FilePath);

            if (gumps.Count == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "No gump classes found in this file.\nThis file may reference gump APIs without defining a class.",
                    Foreground = Avalonia.Media.Brushes.Gray,
                    FontSize = 11,
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap
                });
                return;
            }

            foreach (var gump in gumps)
            {
                BuildGumpAnalysisUI(panel, gump, script);
            }

            header.Text = $"📜 {script.FileName} — {gumps.Count} gump class(es)";
        }
        catch (Exception ex)
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"Analysis error: {ex.Message}",
                Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#f66")),
                FontSize = 11,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap
            });
        }
    }

    internal void ScriptSearch_TextChanged(object? sender, TextChangedEventArgs e)
    {
        FilterScripts();
    }

    internal void SearchOption_Changed(object? sender, RoutedEventArgs e)
    {
        FilterScripts();
    }

    internal void ScriptTemplateFilter_Changed(object? sender, SelectionChangedEventArgs e)
    {
        FilterScripts();
    }

    private void FilterScripts()
    {
        var searchTextBox = CodePanel?.FindControl<TextBox>("ScriptSearchTextBox");
        var filenameCheckbox = CodePanel?.FindControl<CheckBox>("SearchFilenameCheckbox");
        var contentCheckbox = CodePanel?.FindControl<CheckBox>("SearchContentCheckbox");
        var templateFilterCombo = CodePanel?.FindControl<ComboBox>("ScriptTemplateFilterCombo");
        var scriptList = CodePanel?.FindControl<ListBox>("ScriptFileList");

        if (searchTextBox is null || scriptList is null) return;

        string query = searchTextBox.Text?.Trim() ?? string.Empty;
        string tplFilter = templateFilterCombo?.SelectedItem?.ToString() ?? "All Templates";

        IEnumerable<GumpForge.ScriptAnalysis.IndexedScript> filtered = _indexedScripts;

        if (tplFilter == "Any Applied Template")
        {
            filtered = filtered.Where(s => s.AppliedTemplateIds.Count > 0);
        }
        else if (tplFilter.StartsWith("Template: ", StringComparison.Ordinal))
        {
            string tid = tplFilter["Template: ".Length..];
            filtered = filtered.Where(s => s.AppliedTemplateIds.Any(id => id.Equals(tid, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrEmpty(query))
        {
            bool searchFilename = filenameCheckbox?.IsChecked ?? false;
            bool searchContent = contentCheckbox?.IsChecked ?? false;

            filtered = filtered.Where(s =>
            {
                bool match = false;
                if (searchFilename && s.FileName.Contains(query, StringComparison.OrdinalIgnoreCase))
                    match = true;
                if (searchContent && s.Content.Contains(query, StringComparison.OrdinalIgnoreCase))
                    match = true;
                return match;
            });
        }

        _filteredScripts = filtered.ToList();

        // Reset selection before updating ItemsSource to avoid firing SelectionChanged with invalid indices
        scriptList.SelectedIndex = -1;
        scriptList.ItemsSource = _filteredScripts.Select(s => s.DisplayName).ToList();
    }

    /// <summary>
    /// Builds the analysis detail UI for a single discovered gump class.
    /// </summary>
    private void BuildGumpAnalysisUI(StackPanel parent, GumpForge.ScriptAnalysis.DiscoveredGump gump, GumpForge.ScriptAnalysis.IndexedScript script)
    {
        var inputControls = new Dictionary<string, Control>();

        // ── Class header ──
        var classHeader = new Border
        {
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#16213e")),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 6),
            Margin = new Thickness(0, 0, 0, 4)
        };
        var headerStack = new StackPanel { Spacing = 2 };
        headerStack.Children.Add(new TextBlock
        {
            Text = $"class {gump.ClassName} : {gump.BaseClass}",
            FontSize = 14, FontWeight = Avalonia.Media.FontWeight.Bold,
            Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#e94560"))
        });
        if (!string.IsNullOrEmpty(gump.Namespace))
        {
            headerStack.Children.Add(new TextBlock
            {
                Text = $"namespace {gump.Namespace}",
                FontSize = 10, Foreground = Avalonia.Media.Brushes.Gray
            });
        }
        headerStack.Children.Add(new TextBlock
        {
            Text = $"{gump.ElementCount} gump elements | {gump.Conditionals.Count} conditionals | {gump.Variables.Count} parameters",
            FontSize = 10, Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#5bc0de"))
        });
        classHeader.Child = headerStack;
        parent.Children.Add(classHeader);

        // ── Test Variables ──
        if (gump.Variables.Count > 0)
        {
            AddSectionHeader(parent, "🔧 Test Variables (Constructor Parameters)");
            foreach (var v in gump.Variables)
            {
                var varPanel = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
                varPanel.Children.Add(new TextBlock
                {
                    Text = v.TypeName,
                    FontSize = 10,
                    Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#5bc0de")),
                    FontFamily = new Avalonia.Media.FontFamily("Cascadia Code,Consolas,monospace")
                });
                varPanel.Children.Add(new TextBlock
                {
                    Text = v.Name,
                    FontSize = 10,
                    Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#aad6a5")),
                    FontFamily = new Avalonia.Media.FontFamily("Cascadia Code,Consolas,monospace")
                });

                // Auto-populate with active Player Context values instead of "(mock)"
                string defaultValue = v.DefaultValue;
                var mainVmForDefault = this.DataContext as GumpForge.App.ViewModels.MainWindowViewModel;
                if (mainVmForDefault?.SelectedPlayerContext != null)
                {
                    var directVar = mainVmForDefault.SelectedPlayerContext.Variables.FirstOrDefault(x => x.Name.Equals(v.Name, StringComparison.OrdinalIgnoreCase));
                    if (directVar != null && !string.IsNullOrEmpty(directVar.Value))
                    {
                        defaultValue = directVar.Value;
                    }
                    else if (string.IsNullOrEmpty(defaultValue) || defaultValue == "(mock)" || defaultValue == "Player" || defaultValue == "Item")
                    {
                        var tName = v.TypeName.ToLowerInvariant();
                        var pName = v.Name.ToLowerInvariant();

                        if (tName.Contains("mobile") || tName.Contains("player") || pName == "from" || pName == "owner" || pName == "m_from" || pName == "state")
                        {
                            defaultValue = mainVmForDefault.SelectedPlayerContext.Name;
                        }
                        else if (tName.Contains("item") || pName.Contains("item"))
                        {
                            var itemVar = mainVmForDefault.SelectedPlayerContext.Variables.FirstOrDefault(x => x.Name.Equals("ItemName", StringComparison.OrdinalIgnoreCase));
                            defaultValue = itemVar != null ? itemVar.Value : "Item";
                        }
                    }
                }
                if (defaultValue == "(mock)") defaultValue = "";

                // Test input control
                switch (v.Kind)
                {
                    case GumpForge.ScriptAnalysis.VariableKind.Boolean:
                        var cb = new CheckBox
                        {
                            Content = string.Format("= {0}", defaultValue),
                            IsChecked = defaultValue.ToLower() == "true",
                            FontSize = 10,
                            Foreground = Avalonia.Media.Brushes.Gray
                        };
                        varPanel.Children.Add(cb);
                        inputControls[v.Name] = cb;
                        break;

                    case GumpForge.ScriptAnalysis.VariableKind.Enum:
                        if (v.EnumValues.Count > 0)
                        {
                            var selectedEnum = v.EnumValues.FirstOrDefault(ev =>
                                ev.Equals(defaultValue, StringComparison.OrdinalIgnoreCase) ||
                                defaultValue.EndsWith("." + ev, StringComparison.OrdinalIgnoreCase)) ?? v.EnumValues[0];
                            var combo = new ComboBox
                            {
                                ItemsSource = v.EnumValues,
                                SelectedItem = selectedEnum,
                                MinWidth = 140,
                                FontSize = 10,
                                Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#0a0a1a")),
                                Foreground = Avalonia.Media.Brushes.White,
                                BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#333"))
                            };
                            varPanel.Children.Add(combo);
                            inputControls[v.Name] = combo;
                        }
                        else
                        {
                            var enumBox = new TextBox
                            {
                                Text = defaultValue,
                                Width = 120, FontSize = 10,
                                Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#0a0a1a")),
                                Foreground = Avalonia.Media.Brushes.White,
                                BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#333"))
                            };
                            varPanel.Children.Add(enumBox);
                            inputControls[v.Name] = enumBox;
                        }
                        break;

                    case GumpForge.ScriptAnalysis.VariableKind.Integer:
                        if (v.Name.Equals("serial", StringComparison.OrdinalIgnoreCase) && (defaultValue == "0" || defaultValue == ""))
                        {
                            var mainVm = this.DataContext as GumpForge.App.ViewModels.MainWindowViewModel;
                            if (mainVm?.SelectedPlayerContext != null)
                            {
                                defaultValue = mainVm.SelectedPlayerContext.Serial.ToString();
                            }
                        }
                        var numBox = new TextBox
                        {
                            Text = defaultValue,
                            Width = 60, FontSize = 10,
                            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#0a0a1a")),
                            Foreground = Avalonia.Media.Brushes.White,
                            BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#333"))
                        };
                        varPanel.Children.Add(numBox);
                        inputControls[v.Name] = numBox;
                        break;

                    default:
                        var txtBox = new TextBox
                        {
                            Text = defaultValue,
                            Width = 120, FontSize = 10,
                            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#0a0a1a")),
                            Foreground = Avalonia.Media.Brushes.White,
                            BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#333"))
                        };
                        varPanel.Children.Add(txtBox);
                        inputControls[v.Name] = txtBox;
                        break;
                }

                parent.Children.Add(varPanel);
            }
        }

        // ── Gump API Calls ──
        if (gump.GumpCalls.Count > 0)
        {
            AddSectionHeader(parent, $"📐 Gump Elements ({gump.GumpCalls.Count})");
            foreach (var call in gump.GumpCalls.Take(50)) // Cap at 50 for UI performance
            {
                var callPanel = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 4 };

                // Line number
                callPanel.Children.Add(new TextBlock
                {
                    Text = $"L{call.LineNumber}",
                    FontSize = 9, Width = 35,
                    Foreground = Avalonia.Media.Brushes.Gray,
                    FontFamily = new Avalonia.Media.FontFamily("Cascadia Code,Consolas,monospace")
                });

                // Method name
                callPanel.Children.Add(new TextBlock
                {
                    Text = call.MethodName,
                    FontSize = 10,
                    Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#e94560")),
                    FontFamily = new Avalonia.Media.FontFamily("Cascadia Code,Consolas,monospace")
                });

                // Arguments
                callPanel.Children.Add(new TextBlock
                {
                    Text = $"({string.Join(", ", call.Arguments)})",
                    FontSize = 10,
                    Foreground = Avalonia.Media.Brushes.White,
                    FontFamily = new Avalonia.Media.FontFamily("Cascadia Code,Consolas,monospace"),
                    TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
                    MaxWidth = 400
                });

                // Condition badge
                if (call.ConditionExpression is not null)
                {
                    callPanel.Children.Add(new Border
                    {
                        Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#3a2a1a")),
                        CornerRadius = new CornerRadius(3),
                        Padding = new Thickness(4, 1),
                        Margin = new Thickness(4, 0, 0, 0),
                        Child = new TextBlock
                        {
                            Text = $"if {call.ConditionExpression}",
                            FontSize = 8,
                            Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#e9a045")),
                            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
                            MaxWidth = 200
                        }
                    });
                }

                // Dynamic args badge
                if (call.HasDynamicArgs)
                {
                    callPanel.Children.Add(new Border
                    {
                        Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#2a1a3a")),
                        CornerRadius = new CornerRadius(3),
                        Padding = new Thickness(4, 1),
                        Child = new TextBlock
                        {
                            Text = "⚡ dynamic",
                            FontSize = 8,
                            Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#a5c8d6"))
                        }
                    });
                }

                parent.Children.Add(callPanel);
            }

            if (gump.GumpCalls.Count > 50)
            {
                parent.Children.Add(new TextBlock
                {
                    Text = $"... and {gump.GumpCalls.Count - 50} more elements",
                    FontSize = 10, Foreground = Avalonia.Media.Brushes.Gray
                });
            }
        }

        // ── Conditional Branches ──
        if (gump.Conditionals.Count > 0)
        {
            AddSectionHeader(parent, $"🔀 Conditional Branches ({gump.Conditionals.Count})");
            foreach (var cond in gump.Conditionals)
            {
                var condPanel = new Border
                {
                    Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#1a1a2e")),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(6, 4),
                    Margin = new Thickness(0, 1)
                };
                var condStack = new StackPanel { Spacing = 2 };
                condStack.Children.Add(new TextBlock
                {
                    Text = $"if ({cond.Condition})",
                    FontSize = 10,
                    Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#e9a045")),
                    FontFamily = new Avalonia.Media.FontFamily("Cascadia Code,Consolas,monospace"),
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap
                });
                condStack.Children.Add(new TextBlock
                {
                    Text = $"  ✓ true: {cond.TrueBranch.Count} elements  |  ✗ false: {cond.FalseBranch.Count} elements",
                    FontSize = 9, Foreground = Avalonia.Media.Brushes.Gray
                });
                condPanel.Child = condStack;
                parent.Children.Add(condPanel);
            }
        }

        // ── Referenced Files ──
        if (gump.ReferencedFiles.Count > 0)
        {
            AddSectionHeader(parent, $"🔗 Referenced Files ({gump.ReferencedFiles.Count})");
            foreach (var refFile in gump.ReferencedFiles.Distinct().Take(20))
            {
                parent.Children.Add(new TextBlock
                {
                    Text = $"  → {refFile}",
                    FontSize = 10,
                    Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#a5c8d6")),
                    FontFamily = new Avalonia.Media.FontFamily("Cascadia Code,Consolas,monospace")
                });
            }
        }

        // ── Inline Render Status Feedback ──
        var renderStatusLabel = new TextBlock
        {
            Text = string.Empty,
            FontSize = 10,
            Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#8af")),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
            IsVisible = false
        };

        async Task<bool> RenderSelectedGumpAsync()
        {
            var context = new Dictionary<string, string>();
            foreach (var kvp in inputControls)
            {
                if (kvp.Value is CheckBox cb)
                {
                    context[kvp.Key] = (cb.IsChecked == true) ? "true" : "false";
                }
                else if (kvp.Value is ComboBox combo)
                {
                    context[kvp.Key] = combo.SelectedItem?.ToString() ?? "";
                }
                else if (kvp.Value is TextBox tb)
                {
                    context[kvp.Key] = tb.Text ?? "";
                }
            }

            var mainVm = this.DataContext as GumpForge.App.ViewModels.MainWindowViewModel;
            if (mainVm is null)
            {
                renderStatusLabel.Text = "⚠ Main ViewModel not ready.";
                renderStatusLabel.Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#f88"));
                renderStatusLabel.IsVisible = true;
                return false;
            }

            try
            {
                var sourceCode = await File.ReadAllTextAsync(script.FilePath);
                var parser = new GumpForge.Parsers.ServUoParser
                {
                    SourceFilePath = script.FilePath,
                    TargetClassName = gump.ClassName
                };

                if (mainVm.SelectedPlayerContext != null)
                {
                    // Look up AccessLevel and compute IsStaff
                    var accessLevelVar = mainVm.SelectedPlayerContext.Variables.FirstOrDefault(x => x.Name.Equals("AccessLevel", StringComparison.OrdinalIgnoreCase));
                    string accessLevel = accessLevelVar != null ? accessLevelVar.Value : "Player";
                    bool isStaff = !accessLevel.Equals("Player", StringComparison.OrdinalIgnoreCase);

                    // Copy flat context properties
                    parser.EvaluationContext["Name"] = mainVm.SelectedPlayerContext.Name;
                    parser.EvaluationContext["Serial"] = mainVm.SelectedPlayerContext.Serial.ToString();
                    parser.EvaluationContext["AccessLevel"] = accessLevel;
                    parser.EvaluationContext["IsStaff"] = isStaff.ToString().ToLower();

                    foreach (var v in mainVm.SelectedPlayerContext.Variables)
                    {
                        parser.EvaluationContext[v.Name] = v.Value;
                    }

                    // Dynamically map properties for any Mobile/Player parameters
                    var mobileParameters = gump.Variables
                        .Where(v => v.TypeName.Contains("Mobile") || v.TypeName.Contains("Player") || v.Name.Equals("from", StringComparison.OrdinalIgnoreCase) || v.Name.Equals("owner", StringComparison.OrdinalIgnoreCase))
                        .Select(v => v.Name)
                        .Concat(new[] { "from", "owner", "m_From", "m_Owner", "state", "m_Beholder", "m_Beheld", "mobile", "player", "m_Mobile", "m_Player" })
                        .Distinct(StringComparer.OrdinalIgnoreCase);

                    foreach (var prefix in mobileParameters)
                    {
                        parser.EvaluationContext[prefix] = mainVm.SelectedPlayerContext.Name;
                        parser.EvaluationContext[prefix + ".Name"] = mainVm.SelectedPlayerContext.Name;
                        parser.EvaluationContext[prefix + ".Serial"] = mainVm.SelectedPlayerContext.Serial.ToString();
                        parser.EvaluationContext[prefix + ".AccessLevel"] = accessLevel;
                        parser.EvaluationContext[prefix + ".IsStaff"] = isStaff.ToString().ToLower();

                        foreach (var v in mainVm.SelectedPlayerContext.Variables)
                        {
                            parser.EvaluationContext[prefix + "." + v.Name] = v.Value;
                            if (v.Name.StartsWith("Skills.", StringComparison.OrdinalIgnoreCase))
                            {
                                string skillSub = v.Name.Substring("Skills.".Length);
                                int dotIdx = skillSub.IndexOf('.');
                                string skillName = dotIdx > 0 ? skillSub.Substring(0, dotIdx) : skillSub;
                                string propSuffix = dotIdx > 0 ? skillSub.Substring(dotIdx) : "";
                                parser.EvaluationContext[$"{prefix}.Skills[SkillName.{skillName}]{propSuffix}"] = v.Value;
                                parser.EvaluationContext[$"{prefix}.Skills.{skillName}{propSuffix}"] = v.Value;
                            }
                        }
                    }

                    // Also support Item parameters
                    var itemParameters = gump.Variables
                        .Where(v => v.TypeName.Contains("Item") || v.Name.Contains("item", StringComparison.OrdinalIgnoreCase) || v.TypeName.Contains("Book") || v.TypeName.Contains("Container"))
                        .Select(v => v.Name)
                        .Concat(new[] { "item", "target", "m_Item", "book", "m_Book", "container", "m_Container" })
                        .Distinct(StringComparer.OrdinalIgnoreCase);

                    var itemVar = mainVm.SelectedPlayerContext.Variables.FirstOrDefault(x => x.Name.Equals("ItemName", StringComparison.OrdinalIgnoreCase));
                    string itemName = itemVar != null ? itemVar.Value : "Item";
                    var itemIdVar = mainVm.SelectedPlayerContext.Variables.FirstOrDefault(x => x.Name.Equals("ItemID", StringComparison.OrdinalIgnoreCase));
                    string itemId = itemIdVar != null ? itemIdVar.Value : "0";

                    foreach (var prefix in itemParameters)
                    {
                        parser.EvaluationContext[prefix] = itemName;
                        parser.EvaluationContext[prefix + ".Name"] = itemName;
                        parser.EvaluationContext[prefix + ".ItemID"] = itemId;
                        parser.EvaluationContext[prefix + ".Serial"] = itemId;

                        foreach (var v in mainVm.SelectedPlayerContext.Variables)
                        {
                            parser.EvaluationContext[prefix + "." + v.Name] = v.Value;
                        }
                    }
                }

                foreach (var kvp in context)
                {
                    if (kvp.Value != "(mock)")
                    {
                        parser.EvaluationContext[kvp.Key] = kvp.Value;
                    }
                }

                var result = parser.Parse(sourceCode);
                if (result.Document != null)
                {
                    result.Document.GumpClassName = gump.ClassName;
                    result.Document.SourceScriptPath = script.FilePath;
                    mainVm.ResolveElementDimensions(result.Document);
                    int elCount = result.Document.GetAllElements().Count();

                    // Choose the initial visible page like the UO client: Page 1 if present (renders Page 0 + Page 1),
                    // otherwise the first non-empty page, otherwise Page 0.
                    int initialPage = 0;
                    var orderedPages = result.Document.Pages.OrderBy(p => p.PageNumber).ToList();
                    if (orderedPages.Any(p => p.PageNumber == 1 && p.Elements.Count > 0))
                        initialPage = 1;
                    else if (orderedPages.FirstOrDefault(p => p.PageNumber == 0)?.Elements.Count == 0 &&
                             orderedPages.FirstOrDefault(p => p.Elements.Count > 0) is { } nonEmpty)
                        initialPage = nonEmpty.PageNumber;

                    mainVm.Document = result.Document;
                    mainVm.Document.PropertyChanged += (_, _) => mainVm.RegenerateCode();
                    mainVm.UndoStack.Clear();
                    mainVm.Selection.ClearSelection();
                    mainVm.ActivePage = initialPage;
                    mainVm.Canvas.Document = mainVm.Document;
                    mainVm.Canvas.ActivePage = initialPage;
                    mainVm.Canvas.PanX = 0;
                    mainVm.Canvas.PanY = 0;
                    mainVm.Canvas.Zoom = 1.0;
                    mainVm.Layers.Document = mainVm.Document;
                    mainVm.CodePanel.Document = mainVm.Document;
                    mainVm.UpdateLinkedScriptLabel();
                    mainVm.Title = $"GumpForge — {gump.ClassName}";
                    mainVm.StatusMessage = elCount > 0
                        ? $"✅ Rendered {gump.ClassName} ({elCount} elements, Page {initialPage})"
                        : $"⚠ Parsed {gump.ClassName}, but 0 visual elements were produced (check dynamic/conditional parameters)";

                    PushDataContextToDockedViews();
                    mainVm.ForceRepaintCanvas();
                    CanvasView?.FindControl<GumpCanvasControl>("GumpCanvas")?.InvalidateVisual();
                    mainVm.RegenerateCode();
                    mainVm.LogSim(string.Format("Successfully compiled and rendered '{0}' ({1} elements, Page {2}) to canvas.", gump.ClassName, elCount, initialPage));

                    renderStatusLabel.Text = mainVm.StatusMessage;
                    renderStatusLabel.Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(elCount > 0 ? "#aad6a5" : "#fd0"));
                    renderStatusLabel.IsVisible = true;
                    return elCount > 0;
                }
                else if (result.Errors.Count > 0)
                {
                    var errs = string.Join("; ", result.Errors.Select(e => $"L{e.Line}: {e.Message}"));
                    mainVm.StatusMessage = $"⛔ Render failed: {errs}";
                    mainVm.LogSim($"Render error:\n{errs}");
                    renderStatusLabel.Text = mainVm.StatusMessage;
                    renderStatusLabel.Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#f88"));
                    renderStatusLabel.IsVisible = true;
                    return false;
                }
                return false;
            }
            catch (Exception ex)
            {
                mainVm.StatusMessage = $"⛔ Render error: {ex.Message}";
                mainVm.LogSim($"Render error: {ex.Message}");
                renderStatusLabel.Text = mainVm.StatusMessage;
                renderStatusLabel.Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#f88"));
                renderStatusLabel.IsVisible = true;
                return false;
            }
        }

        // ── Render Button ──
        var renderBtn = new Button
        {
            Content = "▶ Render Gump to Canvas",
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#e94560")),
            Foreground = Avalonia.Media.Brushes.White,
            FontWeight = Avalonia.Media.FontWeight.Bold,
            Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)
        };
        renderBtn.Click += async (_, _) => await RenderSelectedGumpAsync();
        parent.Children.Add(renderBtn);

        // ── Render & Apply Active Template Shortcut ──
        var renderApplyBtn = new Button
        {
            Content = "✨ Render & Apply Template...",
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#0f3460")),
            Foreground = Avalonia.Media.Brushes.White,
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
            Margin = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)
        };
        renderApplyBtn.Click += async (_, _) =>
        {
            bool rendered = await RenderSelectedGumpAsync();
            if (rendered && DataContext is MainWindowViewModel vm)
                await OpenApplyTemplateDialogAsync(vm, vm.SelectedCustomTemplate);
        };
        parent.Children.Add(renderApplyBtn);
        parent.Children.Add(renderStatusLabel);
    }

    // ── Template Builder, Approval Preview & Batch Queue ──────

    internal async void OpenTemplateBuilder_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        var builder = new TemplateBuilderWindow(vm, vm.SelectedCustomTemplate);
        var ok = await builder.ShowDialog<bool>(this);
        if (ok && builder.RequestedApplyTemplate is not null)
        {
            await OpenApplyTemplateDialogAsync(vm, builder.RequestedApplyTemplate);
        }
    }

    internal async void ApplyTemplate_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        await OpenApplyTemplateDialogAsync(vm, vm.SelectedCustomTemplate);
    }

    private async Task OpenApplyTemplateDialogAsync(MainWindowViewModel vm, GumpStyleTemplate? template)
    {
        template ??= vm.CustomTemplates.FirstOrDefault();
        if (template is null)
        {
            vm.StatusMessage = "⚠ No templates available — open Template Builder to create one.";
            return;
        }

        if (!vm.Document.GetAllElements().Any())
        {
            vm.StatusMessage = "⚠ Load or design a gump on the canvas before applying a template.";
            return;
        }

        var plan = GumpForge.Core.Services.TemplateEngine.CreatePlan(
            vm.Document,
            template,
            vm.TemplateLibrary.BuildLookup(),
            vm.GetAssetDimensionsDelegate());

        var dlg = new TemplateApprovalWindow(vm, plan);
        var ok = await dlg.ShowDialog<bool>(this);
        if (!ok || dlg.Decision == TemplateApprovalDecision.Cancelled)
            return;

        if (!string.IsNullOrWhiteSpace(dlg.LinkedScriptPath))
            vm.Document.SourceScriptPath = dlg.LinkedScriptPath;

        var commitCmd = GumpForge.Core.Services.TemplateEngine.CreateCommitCommand(vm.Document, dlg.Plan);
        vm.UndoStack.Execute(commitCmd);
        vm.ResolveElementDimensions(vm.Document);
        vm.UpdateLinkedScriptLabel();
        vm.ForceRepaintCanvas();
        vm.RegenerateCode();

        if (dlg.Decision == TemplateApprovalDecision.CommitAndDeployScript && !string.IsNullOrEmpty(vm.ServerScriptsPath))
        {
            await vm.IndexServerScriptsAsync(vm.ServerScriptsPath);
        }
        else if (dlg.Decision == TemplateApprovalDecision.CommitCanvasOnly)
        {
            vm.StatusMessage = $"✅ Applied template '{template.Name}' ({dlg.Plan.EnabledChangeCount} changes, Ctrl+Z to undo)";
        }
    }

    internal async void BatchApplyTemplate_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        if (vm.IndexedScripts.Count == 0)
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Select Server Scripts Folder for Batch Template Apply",
                AllowMultiple = false
            });
            if (folders.Count == 0) return;
            await vm.IndexServerScriptsAsync(folders[0].Path.LocalPath);
        }

        var batchWin = new BatchTemplateApplyWindow(vm, vm.SelectedCustomTemplate);
        await batchWin.ShowDialog<bool>(this);
        if (batchWin.DeployedFileCount > 0)
        {
            vm.StatusMessage = $"🚀 Batch applied template to {batchWin.DeployedFileCount} script(s).";
        }
    }

    internal async void ExtractTemplateFromCanvas_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (!vm.Document.GetAllElements().Any())
        {
            vm.StatusMessage = "⚠ Canvas is empty — load a gump first to extract a template.";
            return;
        }

        var extracted = GumpForge.Core.Services.TemplateExtractor.ExtractFromDocument(
            vm.Document,
            $"{vm.Document.GumpClassName} Theme",
            "Extracted");

        await vm.TemplateLibrary.SaveTemplateAsync(extracted);
        vm.SelectedCustomTemplate = extracted;
        vm.StatusMessage = $"🧪 Extracted template '{extracted.Name}' from current canvas.";

        var builder = new TemplateBuilderWindow(vm, extracted);
        var ok = await builder.ShowDialog<bool>(this);
        if (ok && builder.RequestedApplyTemplate is not null)
        {
            await OpenApplyTemplateDialogAsync(vm, builder.RequestedApplyTemplate);
        }
    }

    internal async void AddSelectedToTemplate_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var tpl = vm.SelectedCustomTemplate;
        if (tpl is null)
        {
            vm.StatusMessage = "⚠ Select a target template in the toolbar first.";
            return;
        }
        if (!vm.Selection.HasSelection)
        {
            vm.StatusMessage = "⚠ Select one or more elements on the canvas first.";
            return;
        }

        var updated = tpl.Clone();
        int added = 0;
        foreach (var el in vm.Selection.SelectedElements)
        {
            var comp = GumpForge.Core.Services.TemplateExtractor.CreateComponentFromElement(el, vm.Document);
            updated.AddedComponents.Add(comp);
            added++;
        }

        await vm.TemplateLibrary.SaveTemplateAsync(updated);
        vm.SelectedCustomTemplate = vm.TemplateLibrary.FindById(updated.Id);
        vm.StatusMessage = $"🧩 Added {added} selected element(s) to template '{updated.Name}'.";
    }

    internal async void ImportTemplateMenu_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import GumpForge Template",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("GumpForge Template") { Patterns = ["*.gftemplate"] }]
        });
        if (files.Count == 0) return;

        var imported = await vm.TemplateLibrary.ImportTemplateAsync(files[0].Path.LocalPath);
        if (imported is not null)
        {
            vm.SelectedCustomTemplate = imported;
            vm.StatusMessage = $"📥 Imported template '{imported.Name}'.";
        }
    }

    internal async void ExportTemplateMenu_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || vm.SelectedCustomTemplate is null) return;

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export GumpForge Template",
            DefaultExtension = "gftemplate",
            SuggestedFileName = GumpForge.Core.Serialization.TemplateSerializer.SanitizeFileName(vm.SelectedCustomTemplate.Name),
            FileTypeChoices = [new FilePickerFileType("GumpForge Template") { Patterns = ["*.gftemplate"] }]
        });
        if (file is null) return;

        await vm.TemplateLibrary.ExportTemplateAsync(vm.SelectedCustomTemplate, file.Path.LocalPath);
        vm.StatusMessage = $"📤 Exported template '{vm.SelectedCustomTemplate.Name}'.";
    }

    private static void AddSectionHeader(StackPanel parent, string text)
    {
        parent.Children.Add(new Border
        {
            Height = 1,
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#333")),
            Margin = new Thickness(0, 4)
        });
        parent.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 11, FontWeight = Avalonia.Media.FontWeight.Bold,
            Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#e94560")),
            Margin = new Thickness(0, 2, 0, 4)
        });
    }
}