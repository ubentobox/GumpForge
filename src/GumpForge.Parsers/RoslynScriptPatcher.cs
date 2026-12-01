using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using GumpForge.Core.Models;
using GumpForge.Core.Services;

namespace GumpForge.Parsers;

public class ScriptPatchResult
{
    public bool Success { get; set; }
    public bool RequiresCompanionScaffold { get; set; }
    public string? CompanionReason { get; set; }
    public string OriginalSource { get; set; } = string.Empty;
    public string PatchedSource { get; set; } = string.Empty;
    public string UnifiedDiff { get; set; } = string.Empty;
    public int PatchedSiteCount { get; set; }
    public int InjectedLineCount { get; set; }
    public int RemovedLineCount { get; set; }
    public int SkippedSiteCount { get; set; }
    public List<string> Warnings { get; } = [];
    public List<string> Notes { get; } = [];

    public bool HasChanges => !string.Equals(OriginalSource, PatchedSource, StringComparison.Ordinal);
}

/// <summary>
/// Safely patches existing ServUO / RunUO / ModernUO C# Gump scripts in-place using Roslyn syntax spans,
/// preserving loops, conditionals, helper methods, comments, and existing OnResponse business logic.
/// </summary>
public static partial class RoslynScriptPatcher
{
    public static ScriptPatchResult PatchSource(
        string originalSource,
        TemplateApplicationPlan plan,
        string? filePath = null)
    {
        var result = new ScriptPatchResult
        {
            OriginalSource = originalSource,
            PatchedSource = originalSource
        };

        if (plan.OriginalSnapshot.IsClientSynthesized)
        {
            result.RequiresCompanionScaffold = true;
            result.CompanionReason =
                $"'{plan.OriginalSnapshot.GumpClassName}' is a client-rendered item (no server-side Gump layout calls in this file). " +
                "Use 'Scaffold Companion Gump' to generate a server-side Gump class and OnDoubleClick wiring snippet.";
            return result;
        }

        var tree = CSharpSyntaxTree.ParseText(originalSource);
        var root = tree.GetCompilationUnitRoot();

        var classDecl = root.DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .FirstOrDefault(c =>
                string.Equals(c.Identifier.Text, plan.OriginalSnapshot.GumpClassName, StringComparison.Ordinal) &&
                c.BaseList?.Types.Any(t => t.ToString().Contains("Gump", StringComparison.Ordinal)) == true)
            ?? root.DescendantNodes()
                .OfType<ClassDeclarationSyntax>()
                .FirstOrDefault(c => c.BaseList?.Types.Any(t => t.ToString().Contains("Gump", StringComparison.Ordinal)) == true);

        if (classDecl is null)
        {
            result.RequiresCompanionScaffold = true;
            result.CompanionReason =
                "No class inheriting from Gump/BaseGump was found in this script. " +
                "You can scaffold a companion server Gump class from the templated canvas instead.";
            return result;
        }

        var sourceText = SourceText.From(originalSource);
        var edits = new List<TextChange>();
        var editedSpans = new HashSet<(int Start, int Length)>();

        void TryAddEdit(TextSpan span, string newText)
        {
            var key = (span.Start, span.Length);
            if (!editedSpans.Add(key)) return;
            // Prevent overlap with previously queued edits
            foreach (var existing in edits)
            {
                if (existing.Span.IntersectsWith(span) && (existing.Span.Length > 0 || span.Length > 0))
                    return;
            }
            edits.Add(new TextChange(span, newText));
        }

        // Index class-level simple const fields so we can patch them safely if unambiguous
        var constFields = IndexConstFields(classDecl);
        var constReplacementRequests = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);

        // Identify partial loop opt-outs (guardrail!)
        var partialLoopSites = new HashSet<string>(StringComparer.Ordinal);
        foreach (var grp in plan.Changes
            .Where(c => !string.IsNullOrEmpty(c.LoopCallSiteId) && c.LoopInstanceCount > 1)
            .GroupBy(c => c.LoopCallSiteId!, StringComparer.Ordinal))
        {
            int enabled = grp.Count(c => c.IsEnabled);
            if (enabled > 0 && enabled < grp.Count())
            {
                partialLoopSites.Add(grp.Key);
                result.Warnings.Add(
                    $"Skipped partial loop opt-out at line {grp.First().SourceProvenance?.LineNumber ?? 0} ({enabled}/{grp.Count()} instances selected). " +
                    "Select all or none of the loop instances to patch the loop call in-place.");
                result.SkippedSiteCount++;
            }
        }

        // Map of all invocations by span for exact lookup
        var invocationsBySpan = classDecl.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .ToDictionary(inv => (inv.Span.Start, inv.Span.Length));

        // 1. Frame Expansion (patch primary background W/H and optionally shift literal X/Y)
        var expansion = plan.Changes.FirstOrDefault(c => c.Kind == TemplateChangeKind.FrameExpansion && c.IsEnabled);
        var expansionShiftDelta = (X: 0, Y: 0);
        if (expansion is not null)
        {
            int expTop = expansion.PropertyChanges.TryGetValue("ExpandTop", out var et) && et is int eti ? eti : 0;
            int expBottom = expansion.PropertyChanges.TryGetValue("ExpandBottom", out var eb) && eb is int ebi ? ebi : 0;
            int expLeft = expansion.PropertyChanges.TryGetValue("ExpandLeft", out var el) && el is int eli ? eli : 0;
            int expRight = expansion.PropertyChanges.TryGetValue("ExpandRight", out var er) && er is int eri ? eri : 0;
            bool shift = expansion.PropertyChanges.TryGetValue("ShiftExisting", out var sh) && sh is bool shb && shb;

            var primaryBg = expansion.TargetElementId.HasValue
                ? plan.OriginalSnapshot.GetAllElements().FirstOrDefault(e => e.Id == expansion.TargetElementId.Value)
                : TemplateEngine.FindPrimaryBackground(plan.OriginalSnapshot);

            if (primaryBg?.SourceInfo is { SpanLength: > 0 } bgSrc &&
                invocationsBySpan.TryGetValue((bgSrc.SpanStart, bgSrc.SpanLength), out var bgInv))
            {
                if (expLeft + expRight != 0 && TryPatchNumericArg(bgInv, 2, primaryBg.Width + expLeft + expRight, TryAddEdit))
                    result.PatchedSiteCount++;
                if (expTop + expBottom != 0 && TryPatchNumericArg(bgInv, 3, primaryBg.Height + expTop + expBottom, TryAddEdit))
                    result.PatchedSiteCount++;
            }

            if (shift && (expLeft != 0 || expTop != 0))
            {
                expansionShiftDelta = (expLeft, expTop);
                var shiftedSites = new HashSet<string>(StringComparer.Ordinal);
                foreach (var elem in plan.OriginalSnapshot.GetAllElements())
                {
                    if (elem == primaryBg || elem.SourceInfo is null || elem.SourceInfo.IsLoopGenerated || elem.SourceInfo.HasDynamicCoords)
                        continue;
                    if (!shiftedSites.Add(elem.SourceInfo.CallSiteId)) continue;
                    if (invocationsBySpan.TryGetValue((elem.SourceInfo.SpanStart, elem.SourceInfo.SpanLength), out var inv))
                    {
                        if (expLeft != 0) TryPatchNumericArg(inv, 0, elem.X + expLeft, TryAddEdit);
                        if (expTop != 0) TryPatchNumericArg(inv, 1, elem.Y + expTop, TryAddEdit);
                    }
                }
            }
        }

        // 2. Patch ModifyElement & UpdateInjectedElement call sites
        var patchedCallSites = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in plan.Changes.Where(c =>
            c.IsEnabled &&
            c.Kind is TemplateChangeKind.ModifyElement or TemplateChangeKind.UpdateInjectedElement))
        {
            var src = change.SourceProvenance;
            if (src is null || src.SpanLength <= 0)
            {
                result.SkippedSiteCount++;
                continue;
            }

            if (!string.IsNullOrEmpty(change.LoopCallSiteId) && partialLoopSites.Contains(change.LoopCallSiteId))
                continue;

            if (!patchedCallSites.Add(src.CallSiteId))
                continue;

            if (!invocationsBySpan.TryGetValue((src.SpanStart, src.SpanLength), out var invocation))
            {
                result.SkippedSiteCount++;
                continue;
            }

            var args = invocation.ArgumentList.Arguments;
            bool siteTouched = false;

            foreach (var (propName, newVal) in change.PropertyChanges)
            {
                // Never overwrite dynamic loop coordinates (e.g. y + i * 20)
                if (propName is "X" or "Y" or "Width" or "Height" && (src.IsLoopGenerated || src.HasDynamicCoords))
                {
                    result.Notes.Add($"Line {src.LineNumber}: Kept dynamic {propName} expression intact.");
                    continue;
                }

                int argIdx = ResolveArgumentIndex(src.MethodName, propName);
                if (argIdx < 0) continue;

                // Special case: AddImage(x, y, gumpId) adding a 4th hue argument
                if (src.MethodName is "AddImage" or "AddGumpPicture" && propName == "Hue" && args.Count == 3 && newVal is int newHue)
                {
                    var lastArgSpan = args[2].Span;
                    TryAddEdit(new TextSpan(lastArgSpan.End, 0), $", {newHue}");
                    siteTouched = true;
                    continue;
                }

                if (argIdx >= args.Count) continue;
                var argExpr = args[argIdx].Expression;

                if (newVal is int intVal)
                {
                    // Adjust X/Y if frame expansion also shifted this element
                    if (propName == "X" && expansionShiftDelta.X != 0) intVal += expansionShiftDelta.X;
                    if (propName == "Y" && expansionShiftDelta.Y != 0) intVal += expansionShiftDelta.Y;

                    if (IsLiteralIntExpression(argExpr))
                    {
                        string formatted = FormatIntMatchingOriginal(argExpr.ToString(), intVal);
                        TryAddEdit(argExpr.Span, formatted);
                        siteTouched = true;
                    }
                    else if (argExpr is IdentifierNameSyntax idSyntax && constFields.ContainsKey(idSyntax.Identifier.Text))
                    {
                        // Track const replacement; if unambiguous we'll patch the const or fall back to argument
                        if (!constReplacementRequests.TryGetValue(idSyntax.Identifier.Text, out var set))
                        {
                            set = [];
                            constReplacementRequests[idSyntax.Identifier.Text] = set;
                        }
                        set.Add(intVal);
                        // Also patch call site directly only if conflicting later; store tuple for pass 2
                        siteTouched = true;
                    }
                    else
                    {
                        // Dynamic expression explicitly opted-in by user? Replace only if not coord
                        if (change.HasDynamicWarning && propName is not ("X" or "Y" or "Width" or "Height"))
                        {
                            TryAddEdit(argExpr.Span, intVal.ToString(CultureInfo.InvariantCulture));
                            siteTouched = true;
                        }
                        else
                        {
                            result.Notes.Add($"Line {src.LineNumber}: Skipped dynamic expression '{argExpr}' for {propName}.");
                        }
                    }
                }
                else if (newVal is bool boolVal)
                {
                    if (argExpr is LiteralExpressionSyntax)
                    {
                        TryAddEdit(argExpr.Span, boolVal ? "true" : "false");
                        siteTouched = true;
                    }
                }
                else if (newVal is string strVal)
                {
                    if (argExpr is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression))
                    {
                        string replacement = FormatStringMatchingOriginal(lit.ToString(), strVal);
                        TryAddEdit(argExpr.Span, replacement);
                        siteTouched = true;
                    }
                    else
                    {
                        result.Notes.Add($"Line {src.LineNumber}: Skipped dynamic text expression '{argExpr}'.");
                    }
                }
            }

            if (siteTouched)
                result.PatchedSiteCount++;
        }

        // Resolve const field edits (patch const definition if unambiguous, otherwise patch individual call arguments)
        foreach (var (constName, requestedValues) in constReplacementRequests)
        {
            if (requestedValues.Count == 1 && constFields.TryGetValue(constName, out var constInitExpr))
            {
                int targetVal = requestedValues.First();
                string formatted = FormatIntMatchingOriginal(constInitExpr.ToString(), targetVal);
                TryAddEdit(constInitExpr.Span, formatted);
                result.Notes.Add($"Updated const '{constName}' → {formatted}.");
            }
            else if (requestedValues.Count > 1)
            {
                // Conflicting values for same const across different roles — patch call sites individually
                foreach (var change in plan.Changes.Where(c => c.IsEnabled && c.SourceProvenance is { SpanLength: > 0 }))
                {
                    if (!invocationsBySpan.TryGetValue((change.SourceProvenance!.SpanStart, change.SourceProvenance.SpanLength), out var inv))
                        continue;
                    foreach (var (prop, val) in change.PropertyChanges)
                    {
                        if (val is not int iv) continue;
                        int idx = ResolveArgumentIndex(change.SourceProvenance.MethodName, prop);
                        if (idx >= 0 && idx < inv.ArgumentList.Arguments.Count &&
                            inv.ArgumentList.Arguments[idx].Expression is IdentifierNameSyntax id &&
                            string.Equals(id.Identifier.Text, constName, StringComparison.OrdinalIgnoreCase))
                        {
                            TryAddEdit(id.Span, iv.ToString(CultureInfo.InvariantCulture));
                        }
                    }
                }
            }
        }

        // 3. Patch Document Behavior Flags (Closable, Disposable, Dragable, Resizable)
        var ctor = SelectPrimaryConstructor(classDecl);
        var flagChanges = plan.Changes.Where(c => c.IsEnabled && c.Kind == TemplateChangeKind.DocumentFlag).ToList();
        if (flagChanges.Count > 0 && ctor?.Body is not null)
        {
            var assignments = ctor.Body.DescendantNodes().OfType<AssignmentExpressionSyntax>().ToList();
            var missingFlags = new List<string>();
            string ctorIndent = DetectIndentation(originalSource, ctor.Body.OpenBraceToken.SpanStart) + "    ";

            foreach (var fc in flagChanges)
            {
                foreach (var (key, val) in fc.PropertyChanges)
                {
                    if (val is not bool b) continue;
                    string csharpProp = key switch
                    {
                        "IsClosable" => "Closable",
                        "IsDisposable" => "Disposable",
                        "IsDraggable" => "Dragable",
                        "IsResizable" => "Resizable",
                        _ => string.Empty
                    };
                    if (string.IsNullOrEmpty(csharpProp)) continue;

                    var existingAssign = assignments.FirstOrDefault(a =>
                    {
                        var left = a.Left.ToString().Replace("this.", "").Trim();
                        return left.Equals(csharpProp, StringComparison.OrdinalIgnoreCase) ||
                               (csharpProp == "Dragable" && left.Equals("Draggable", StringComparison.OrdinalIgnoreCase));
                    });

                    if (existingAssign is not null)
                    {
                        TryAddEdit(existingAssign.Right.Span, b ? "true" : "false");
                        result.PatchedSiteCount++;
                    }
                    else
                    {
                        missingFlags.Add($"{ctorIndent}{csharpProp} = {(b ? "true" : "false")};");
                    }
                }
            }

            if (missingFlags.Count > 0)
            {
                int insertPos = ctor.Body.OpenBraceToken.Span.End;
                TryAddEdit(new TextSpan(insertPos, 0), "\n" + string.Join("\n", missingFlags));
                result.InjectedLineCount += missingFlags.Count;
            }
        }

        // 4. Remove Elements (e.g., Remove AlphaRegion policy)
        var removedCallSites = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rem in plan.Changes.Where(c => c.IsEnabled && c.Kind == TemplateChangeKind.RemoveElement))
        {
            var src = rem.SourceProvenance;
            if (src is null || src.SpanLength <= 0 || !removedCallSites.Add(src.CallSiteId)) continue;
            if (!invocationsBySpan.TryGetValue((src.SpanStart, src.SpanLength), out var inv)) continue;

            var stmt = inv.FirstAncestorOrSelf<ExpressionStatementSyntax>();
            if (stmt is not null)
            {
                TryAddEdit(stmt.Span, $"/* Removed by GumpForge template '{plan.EffectiveTemplate.Name}': {stmt} */");
                result.RemovedLineCount++;
            }
        }

        // 5. Inject New Structural Components (AddElement)
        var addedChanges = plan.Changes.Where(c => c.IsEnabled && c.Kind == TemplateChangeKind.AddElement && c.AddedElementPrototype is not null).ToList();
        if (addedChanges.Count > 0 && ctor?.Body is not null)
        {
            string indent = DetectStatementIndentation(originalSource, ctor.Body);
            bool emitMarkers = plan.EffectiveTemplate.Layout.EffectiveEmitCSharpMarkerComments;

            // Group added elements by page
            var byPage = addedChanges.GroupBy(c => c.PageNumber).OrderBy(g => g.Key);
            var addPageInvocations = ctor.Body.Statements
                .OfType<ExpressionStatementSyntax>()
                .Select(s => (Stmt: s, Inv: s.Expression as InvocationExpressionSyntax))
                .Where(x => x.Inv is not null && GetMethodName(x.Inv) == "AddPage")
                .ToList();

            var endOfCtorLines = new List<string>();
            int? lastEmittedPage = null;

            foreach (var pageGroup in byPage)
            {
                int targetPage = pageGroup.Key;
                var matchingPageStmt = addPageInvocations.FirstOrDefault(x =>
                    x.Inv!.ArgumentList.Arguments.Count >= 1 &&
                    int.TryParse(x.Inv.ArgumentList.Arguments[0].Expression.ToString().Trim(), out int p) &&
                    p == targetPage);

                var behindLines = new List<string>();
                var frontLines = new List<string>();

                foreach (var addChange in pageGroup)
                {
                    string call = EmitServUoElementCall(addChange.AddedElementPrototype!);
                    if (emitMarkers)
                    {
                        string partId = addChange.SourceComponent?.ComponentId ?? addChange.AddedElementPrototype!.TemplateInfo?.ComponentId ?? "part";
                        call += $" // [GumpForge:Template={plan.EffectiveTemplate.Id},Part={partId}]";
                    }

                    if (addChange.InsertBehindExisting)
                        behindLines.Add(indent + call);
                    else
                        frontLines.Add(indent + call);
                }

                // Behind-existing elements go right after AddPage(targetPage);
                if (behindLines.Count > 0 && matchingPageStmt.Stmt is not null)
                {
                    int insertPos = matchingPageStmt.Stmt.FullSpan.End;
                    TryAddEdit(new TextSpan(insertPos, 0), string.Join("\n", behindLines) + "\n");
                    result.InjectedLineCount += behindLines.Count;
                    behindLines.Clear();
                }

                // Foreground additions: if targetPage has a subsequent AddPage, insert right before it; else append at end of ctor
                if (frontLines.Count > 0 || behindLines.Count > 0)
                {
                    var allRemaining = behindLines.Concat(frontLines).ToList();
                    if (matchingPageStmt.Stmt is not null)
                    {
                        var nextPageStmt = addPageInvocations
                            .FirstOrDefault(x => x.Stmt.SpanStart > matchingPageStmt.Stmt.SpanStart);
                        if (nextPageStmt.Stmt is not null)
                        {
                            int insertPos = nextPageStmt.Stmt.SpanStart;
                            TryAddEdit(new TextSpan(insertPos, 0), string.Join("\n", allRemaining) + "\n" + indent);
                            result.InjectedLineCount += allRemaining.Count;
                            continue;
                        }
                    }

                    if (lastEmittedPage != targetPage)
                    {
                        endOfCtorLines.Add($"{indent}AddPage({targetPage});");
                        lastEmittedPage = targetPage;
                    }
                    endOfCtorLines.AddRange(allRemaining);
                }
            }

            if (endOfCtorLines.Count > 0)
            {
                int closeBracePos = ctor.Body.CloseBraceToken.SpanStart;
                string block = "\n" + string.Join("\n", endOfCtorLines) + "\n";
                TryAddEdit(new TextSpan(closeBracePos, 0), block);
                result.InjectedLineCount += endOfCtorLines.Count;
            }
        }

        // 6. Inject OnResponse C# snippets for newly added Reply buttons
        var addedReplyButtons = addedChanges
            .Where(c => c.AddedElementPrototype is GumpButton { ButtonType: GumpButtonType.Reply })
            .Select(c => (Button: (GumpButton)c.AddedElementPrototype!, Component: c.SourceComponent))
            .ToList();

        if (addedReplyButtons.Count > 0)
        {
            InjectOnResponseHandlers(classDecl, originalSource, addedReplyButtons, plan.EffectiveTemplate.Id, TryAddEdit, result);
        }

        // 7. Stamp / update class-level AppliedTemplate marker comment
        if (plan.EffectiveTemplate.Layout.EffectiveEmitCSharpMarkerComments &&
            (edits.Count > 0 || result.PatchedSiteCount > 0 || result.InjectedLineCount > 0))
        {
            string markerLine = $"// [GumpForge:AppliedTemplate={plan.EffectiveTemplate.Id}]";
            var existingMarker = AppliedTemplateMarkerRegex().Match(originalSource);
            if (existingMarker.Success)
            {
                TryAddEdit(new TextSpan(existingMarker.Index, existingMarker.Length), markerLine);
            }
            else
            {
                string classIndent = DetectIndentation(originalSource, classDecl.SpanStart);
                TryAddEdit(new TextSpan(classDecl.SpanStart, 0), markerLine + "\n" + classIndent);
            }
        }

        // Apply all collected TextChanges atomically
        var orderedEdits = edits.OrderBy(e => e.Span.Start).ToList();
        if (orderedEdits.Count > 0)
        {
            var patchedText = sourceText.WithChanges(orderedEdits);
            result.PatchedSource = patchedText.ToString();
        }

        result.UnifiedDiff = BuildUnifiedDiff(originalSource, result.PatchedSource, filePath ?? $"{classDecl.Identifier.Text}.cs");
        result.Success = true;
        return result;
    }

    /// <summary>
    /// Writes patched C# source to disk after creating a safe .bak backup file.
    /// Returns the backup file path created.
    /// </summary>
    public static async Task<string> DeployWithBackupAsync(string filePath, string patchedSource)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("Target server script file not found.", filePath);

        string backupPath = filePath + ".bak";
        if (File.Exists(backupPath))
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            backupPath = $"{filePath}.{stamp}.bak";
        }

        File.Copy(filePath, backupPath, overwrite: false);
        await File.WriteAllTextAsync(filePath, patchedSource, Encoding.UTF8);
        return backupPath;
    }

    // ── Private Roslyn Helpers ──────────────────────────────────

    private static void InjectOnResponseHandlers(
        ClassDeclarationSyntax classDecl,
        string originalSource,
        List<(GumpButton Button, TemplateAddedComponent? Component)> buttons,
        string templateId,
        Action<TextSpan, string> tryAddEdit,
        ScriptPatchResult result)
    {
        var onResponse = classDecl.Members
            .OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(m => m.Identifier.Text.Equals("OnResponse", StringComparison.Ordinal));

        if (onResponse?.Body is null)
        {
            result.Notes.Add("No OnResponse method found to inject button handler stubs.");
            return;
        }

        var existingSwitch = onResponse.Body.DescendantNodes()
            .OfType<SwitchStatementSyntax>()
            .FirstOrDefault(sw => sw.Expression.ToString().Contains("ButtonID", StringComparison.OrdinalIgnoreCase));

        if (existingSwitch is not null)
        {
            // Collect existing numeric case labels to avoid duplicate cases
            var existingCases = new HashSet<int>();
            foreach (var lbl in existingSwitch.Sections.SelectMany(s => s.Labels).OfType<CaseSwitchLabelSyntax>())
            {
                if (int.TryParse(lbl.Value.ToString().Trim(), out int caseId))
                    existingCases.Add(caseId);
            }

            string swIndent = DetectIndentation(originalSource, existingSwitch.OpenBraceToken.SpanStart) + "    ";
            var sb = new StringBuilder();
            int added = 0;

            foreach (var (btn, comp) in buttons)
            {
                if (existingCases.Contains(btn.ButtonId)) continue;
                existingCases.Add(btn.ButtonId);

                string snippet = !string.IsNullOrWhiteSpace(comp?.OnResponseSnippet)
                    ? comp!.OnResponseSnippet.Trim()
                    : $"// TODO: Handle template button '{btn.Name}' ({templateId})";

                sb.AppendLine($"{swIndent}case {btn.ButtonId}: // [GumpForge:Template={templateId}]");
                foreach (var line in snippet.Split('\n'))
                    sb.AppendLine($"{swIndent}    {line.TrimEnd('\r')}");
                sb.AppendLine($"{swIndent}    break;");
                added++;
            }

            if (added > 0)
            {
                tryAddEdit(new TextSpan(existingSwitch.CloseBraceToken.SpanStart, 0), "\n" + sb);
                result.InjectedLineCount += added * 3;
            }
        }
        else
        {
            // No switch(info.ButtonID) — add clean if blocks near start of OnResponse
            string bodyIndent = DetectStatementIndentation(originalSource, onResponse.Body);
            var sb = new StringBuilder();
            int added = 0;

            foreach (var (btn, comp) in buttons)
            {
                if (btn.ButtonId == 0 && string.IsNullOrWhiteSpace(comp?.OnResponseSnippet))
                    continue; // ButtonId 0 closes automatically in UO

                string snippet = !string.IsNullOrWhiteSpace(comp?.OnResponseSnippet)
                    ? comp!.OnResponseSnippet.Trim()
                    : $"// TODO: Handle template button '{btn.Name}'";

                sb.AppendLine($"{bodyIndent}if (info.ButtonID == {btn.ButtonId}) // [GumpForge:Template={templateId}]");
                sb.AppendLine($"{bodyIndent}{{");
                foreach (var line in snippet.Split('\n'))
                    sb.AppendLine($"{bodyIndent}    {line.TrimEnd('\r')}");
                sb.AppendLine($"{bodyIndent}    return;");
                sb.AppendLine($"{bodyIndent}}}");
                added++;
            }

            if (added > 0)
            {
                tryAddEdit(new TextSpan(onResponse.Body.OpenBraceToken.Span.End, 0), "\n" + sb);
                result.InjectedLineCount += added * 5;
            }
        }
    }

    private static Dictionary<string, ExpressionSyntax> IndexConstFields(ClassDeclarationSyntax classDecl)
    {
        var map = new Dictionary<string, ExpressionSyntax>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in classDecl.Members.OfType<FieldDeclarationSyntax>())
        {
            if (!field.Modifiers.Any(m => m.IsKind(SyntaxKind.ConstKeyword))) continue;
            foreach (var v in field.Declaration.Variables)
            {
                if (v.Initializer is not null && IsLiteralIntExpression(v.Initializer.Value))
                    map[v.Identifier.Text] = v.Initializer.Value;
            }
        }
        return map;
    }

    private static ConstructorDeclarationSyntax? SelectPrimaryConstructor(ClassDeclarationSyntax classDecl)
    {
        return classDecl.Members
            .OfType<ConstructorDeclarationSyntax>()
            .OrderByDescending(c => c.Body?.DescendantNodes().Count() ?? 0)
            .FirstOrDefault();
    }

    private static bool TryPatchNumericArg(InvocationExpressionSyntax inv, int argIndex, int newValue, Action<TextSpan, string> tryAddEdit)
    {
        if (argIndex < 0 || argIndex >= inv.ArgumentList.Arguments.Count) return false;
        var expr = inv.ArgumentList.Arguments[argIndex].Expression;
        if (!IsLiteralIntExpression(expr)) return false;

        tryAddEdit(expr.Span, FormatIntMatchingOriginal(expr.ToString(), newValue));
        return true;
    }

    private static bool IsLiteralIntExpression(ExpressionSyntax expr) => expr switch
    {
        LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.NumericLiteralExpression) => true,
        PrefixUnaryExpressionSyntax u when u.Operand is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.NumericLiteralExpression) => true,
        _ => false
    };

    private static string FormatIntMatchingOriginal(string originalExpr, int newValue)
    {
        string trimmed = originalExpr.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            bool upper = trimmed.Length > 2 && trimmed[2..].Any(char.IsUpper);
            return upper ? $"0x{newValue:X}" : $"0x{newValue:x}";
        }
        return newValue.ToString(CultureInfo.InvariantCulture);
    }

    private static string FormatStringMatchingOriginal(string originalLiteral, string newValue)
    {
        if (originalLiteral.StartsWith("@\"", StringComparison.Ordinal))
            return $"@\"{newValue.Replace("\"", "\"\"")}\"";

        string escaped = newValue
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\r", "\\r")
            .Replace("\n", "\\n");
        return $"\"{escaped}\"";
    }

    private static int ResolveArgumentIndex(string methodName, string propertyName) => (methodName, propertyName) switch
    {
        ("AddBackground" or "AddResizeGump" or "AddImageTiled", "X") => 0,
        ("AddBackground" or "AddResizeGump" or "AddImageTiled", "Y") => 1,
        ("AddBackground" or "AddResizeGump" or "AddImageTiled", "Width") => 2,
        ("AddBackground" or "AddResizeGump" or "AddImageTiled", "Height") => 3,
        ("AddBackground" or "AddResizeGump" or "AddImageTiled", "GumpId") => 4,

        ("AddImage" or "AddGumpPicture" or "AddSpriteImage", "X") => 0,
        ("AddImage" or "AddGumpPicture" or "AddSpriteImage", "Y") => 1,
        ("AddImage" or "AddGumpPicture" or "AddSpriteImage", "GumpId") => 2,
        ("AddImage" or "AddGumpPicture", "Hue") => 3,

        ("AddAlphaRegion", "X") => 0,
        ("AddAlphaRegion", "Y") => 1,
        ("AddAlphaRegion", "Width") => 2,
        ("AddAlphaRegion", "Height") => 3,

        ("AddButton" or "AddImageTiledButton", "X") => 0,
        ("AddButton" or "AddImageTiledButton", "Y") => 1,
        ("AddButton" or "AddImageTiledButton", "NormalId") => 2,
        ("AddButton" or "AddImageTiledButton", "PressedId") => 3,

        ("AddCheck" or "AddRadio", "X") => 0,
        ("AddCheck" or "AddRadio", "Y") => 1,
        ("AddCheck" or "AddRadio", "InactiveId") => 2,
        ("AddCheck" or "AddRadio", "ActiveId") => 3,

        ("AddLabel", "X") => 0,
        ("AddLabel", "Y") => 1,
        ("AddLabel", "Hue") => 2,
        ("AddLabel", "Text") => 3,

        ("AddLabelCropped", "X") => 0,
        ("AddLabelCropped", "Y") => 1,
        ("AddLabelCropped", "Width") => 2,
        ("AddLabelCropped", "Height") => 3,
        ("AddLabelCropped", "Hue") => 4,
        ("AddLabelCropped", "Text") => 5,

        ("AddTextEntry" or "AddTextEntryLimited", "X") => 0,
        ("AddTextEntry" or "AddTextEntryLimited", "Y") => 1,
        ("AddTextEntry" or "AddTextEntryLimited", "Width") => 2,
        ("AddTextEntry" or "AddTextEntryLimited", "Height") => 3,
        ("AddTextEntry" or "AddTextEntryLimited", "Hue") => 4,

        ("AddHtml", "X") => 0,
        ("AddHtml", "Y") => 1,
        ("AddHtml", "Width") => 2,
        ("AddHtml", "Height") => 3,
        ("AddHtml", "Text") => 4,
        ("AddHtml", "HasBackground") => 5,
        ("AddHtml", "HasScrollbar") => 6,

        _ => -1
    };

    private static string EmitServUoElementCall(GumpElement el) => el switch
    {
        GumpBackground bg => $"AddBackground({bg.X}, {bg.Y}, {bg.Width}, {bg.Height}, {bg.GumpId});",
        GumpImage img when img.Hue != 0 => $"AddImage({img.X}, {img.Y}, {img.GumpId}, {img.Hue});",
        GumpImage img => $"AddImage({img.X}, {img.Y}, {img.GumpId});",
        GumpImageTiled t => $"AddImageTiled({t.X}, {t.Y}, {t.Width}, {t.Height}, {t.GumpId});",
        GumpAlphaRegion a => $"AddAlphaRegion({a.X}, {a.Y}, {a.Width}, {a.Height});",
        GumpButton b => $"AddButton({b.X}, {b.Y}, {b.NormalId}, {b.PressedId}, {b.ButtonId}, GumpButtonType.{b.ButtonType}, {b.Param});",
        GumpLabel l => $"AddLabel({l.X}, {l.Y}, {l.Hue}, @\"{l.Text.Replace("\"", "\"\"")}\");",
        GumpHtml h => $"AddHtml({h.X}, {h.Y}, {h.Width}, {h.Height}, @\"{h.Text.Replace("\"", "\"\"")}\", {(h.HasBackground ? "true" : "false")}, {(h.HasScrollbar ? "true" : "false")});",
        _ => $"// Unsupported injected element: {el.ElementType}"
    };

    private static string GetMethodName(InvocationExpressionSyntax inv) => inv.Expression switch
    {
        MemberAccessExpressionSyntax ma => ma.Name.Identifier.Text,
        IdentifierNameSyntax id => id.Identifier.Text,
        _ => string.Empty
    };

    private static string DetectIndentation(string source, int pos)
    {
        int lineStart = source.LastIndexOf('\n', Math.Max(0, Math.Min(pos, source.Length - 1)));
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        int end = lineStart;
        while (end < source.Length && (source[end] == ' ' || source[end] == '\t'))
            end++;
        return source[lineStart..end];
    }

    private static string DetectStatementIndentation(string source, BlockSyntax body)
    {
        if (body.Statements.Count > 0)
            return DetectIndentation(source, body.Statements[0].SpanStart);
        return DetectIndentation(source, body.OpenBraceToken.SpanStart) + "    ";
    }

    /// <summary>
    /// Generates a concise unified diff between original and patched source lines.
    /// </summary>
    public static string BuildUnifiedDiff(string original, string patched, string fileName)
    {
        if (string.Equals(original, patched, StringComparison.Ordinal))
            return $"--- a/{Path.GetFileName(fileName)}\n+++ b/{Path.GetFileName(fileName)}\n(No C# changes)";

        var a = original.Replace("\r\n", "\n").Split('\n');
        var b = patched.Replace("\r\n", "\n").Split('\n');

        // Fast prefix/suffix trim before LCS so large server files diff instantaneously
        int prefix = 0;
        while (prefix < a.Length && prefix < b.Length && a[prefix] == b[prefix])
            prefix++;

        int suffix = 0;
        while (suffix < a.Length - prefix && suffix < b.Length - prefix &&
               a[a.Length - 1 - suffix] == b[b.Length - 1 - suffix])
            suffix++;

        var midA = a[prefix..(a.Length - suffix)];
        var midB = b[prefix..(b.Length - suffix)];

        var diffOps = new List<(char Op, int LineA, int LineB, string Text)>();
        for (int i = 0; i < prefix; i++)
            diffOps.Add((' ', i + 1, i + 1, a[i]));

        if (midA.Length * midB.Length <= 400_000)
        {
            var lcs = ComputeLcsDiff(midA, midB, prefix + 1, prefix + 1);
            diffOps.AddRange(lcs);
        }
        else
        {
            for (int i = 0; i < midA.Length; i++) diffOps.Add(('-', prefix + i + 1, prefix + 1, midA[i]));
            for (int j = 0; j < midB.Length; j++) diffOps.Add(('+', prefix + 1, prefix + j + 1, midB[j]));
        }

        for (int i = 0; i < suffix; i++)
        {
            int la = a.Length - suffix + i + 1;
            int lb = b.Length - suffix + i + 1;
            diffOps.Add((' ', la, lb, a[a.Length - suffix + i]));
        }

        // Render compact hunks with 3 lines of context
        var sb = new StringBuilder();
        sb.AppendLine($"--- a/{Path.GetFileName(fileName)}");
        sb.AppendLine($"+++ b/{Path.GetFileName(fileName)}");

        const int context = 3;
        int idx = 0;
        while (idx < diffOps.Count)
        {
            if (diffOps[idx].Op == ' ')
            {
                idx++;
                continue;
            }

            int start = Math.Max(0, idx - context);
            int end = idx;
            while (end < diffOps.Count)
            {
                if (diffOps[end].Op != ' ')
                {
                    end++;
                    continue;
                }
                int nextChange = end;
                while (nextChange < diffOps.Count && nextChange - end <= context * 2 && diffOps[nextChange].Op == ' ')
                    nextChange++;
                if (nextChange < diffOps.Count && diffOps[nextChange].Op != ' ')
                    end = nextChange;
                else
                    break;
            }
            int hunkEnd = Math.Min(diffOps.Count, end + context);

            var first = diffOps[start];
            int countA = diffOps.Skip(start).Take(hunkEnd - start).Count(o => o.Op is ' ' or '-');
            int countB = diffOps.Skip(start).Take(hunkEnd - start).Count(o => o.Op is ' ' or '+');
            sb.AppendLine($"@@ -{first.LineA},{countA} +{first.LineB},{countB} @@");

            for (int k = start; k < hunkEnd; k++)
                sb.AppendLine($"{diffOps[k].Op}{diffOps[k].Text}");

            idx = hunkEnd;
        }

        return sb.ToString().TrimEnd();
    }

    private static List<(char Op, int LineA, int LineB, string Text)> ComputeLcsDiff(
        string[] a, string[] b, int startLineA, int startLineB)
    {
        int n = a.Length;
        int m = b.Length;
        var dp = new int[n + 1, m + 1];

        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = m - 1; j >= 0; j--)
            {
                dp[i, j] = a[i] == b[j]
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }

        var ops = new List<(char Op, int LineA, int LineB, string Text)>();
        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (a[x] == b[y])
            {
                ops.Add((' ', startLineA + x, startLineB + y, a[x]));
                x++; y++;
            }
            else if (dp[x + 1, y] >= dp[x, y + 1])
            {
                ops.Add(('-', startLineA + x, startLineB + y, a[x]));
                x++;
            }
            else
            {
                ops.Add(('+', startLineA + x, startLineB + y, b[y]));
                y++;
            }
        }
        while (x < n) { ops.Add(('-', startLineA + x, startLineB + y, a[x])); x++; }
        while (y < m) { ops.Add(('+', startLineA + x, startLineB + y, b[y])); y++; }
        return ops;
    }

    [GeneratedRegex(@"//\s*\[GumpForge:AppliedTemplate=[^\]]+\]", RegexOptions.IgnoreCase)]
    private static partial Regex AppliedTemplateMarkerRegex();
}
