using System.Text;
using GumpForge.Core.Models;
using GumpForge.Core.Services;

namespace GumpForge.Parsers;

public class CompanionGumpScaffoldResult
{
    public string GumpClassName { get; set; } = string.Empty;
    public string SuggestedFileName { get; set; } = string.Empty;
    public string GumpSourceCode { get; set; } = string.Empty;
    public string OnDoubleClickHookSnippet { get; set; } = string.Empty;
}

/// <summary>
/// Generates a ready-to-compile server-side companion Gump class and OnDoubleClick wiring snippet
/// for client-rendered UO items (like vanilla Spellbook.cs, Container, or BaseBook) after applying a template.
/// Emits strict C# 4.0-compatible syntax so it compiles cleanly on Ultima-Adventures, RunUO, and ServUO.
/// </summary>
public static class CompanionGumpScaffolder
{
    public static CompanionGumpScaffoldResult Generate(
        GumpDocument templatedDoc,
        TemplateApplicationPlan? plan = null)
    {
        string itemClass = string.IsNullOrWhiteSpace(templatedDoc.GumpClassName)
            ? "CustomItem"
            : templatedDoc.GumpClassName;

        string gumpClassName = itemClass.EndsWith("Gump", StringComparison.OrdinalIgnoreCase)
            ? itemClass
            : $"{itemClass}Gump";

        string ns = string.IsNullOrWhiteSpace(templatedDoc.Namespace)
            ? "Server.Gumps"
            : templatedDoc.Namespace;

        bool isSpellbook = itemClass.Contains("Spellbook", StringComparison.OrdinalIgnoreCase);
        string paramType = isSpellbook ? "Spellbook" : "Item";
        string paramName = isSpellbook ? "book" : "item";

        // Gather OnResponse snippets for injected template buttons
        var snippetByButtonId = new Dictionary<int, string>();
        if (plan is not null)
        {
            foreach (var ch in plan.Changes.Where(c => c.IsEnabled && c.AddedElementPrototype is GumpButton && c.SourceComponent is not null))
            {
                var btn = (GumpButton)ch.AddedElementPrototype!;
                if (!string.IsNullOrWhiteSpace(ch.SourceComponent!.OnResponseSnippet))
                    snippetByButtonId[btn.ButtonId] = ch.SourceComponent.OnResponseSnippet.Trim();
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("using System;");
        sb.AppendLine("using Server;");
        sb.AppendLine("using Server.Gumps;");
        sb.AppendLine("using Server.Items;");
        sb.AppendLine("using Server.Network;");
        if (isSpellbook)
            sb.AppendLine("using Server.Spells;");
        sb.AppendLine();
        sb.AppendLine(string.Format("namespace {0}", ns));
        sb.AppendLine("{");

        if (!string.IsNullOrWhiteSpace(templatedDoc.AppliedTemplateId))
        {
            sb.AppendLine(string.Format("    // [GumpForge:AppliedTemplate={0}]", templatedDoc.AppliedTemplateId));
        }

        sb.AppendLine(string.Format("    public class {0} : Gump", gumpClassName));
        sb.AppendLine("    {");
        sb.AppendLine("        private Mobile m_From;");
        sb.AppendLine(string.Format("        private {0} m_Target;", paramType));
        sb.AppendLine();
        sb.AppendLine(string.Format("        public {0}(Mobile from, {1} {2}) : base({3}, {4})",
            gumpClassName, paramType, paramName, templatedDoc.GumpX, templatedDoc.GumpY));
        sb.AppendLine("        {");
        sb.AppendLine("            m_From = from;");
        sb.AppendLine(string.Format("            m_Target = {0};", paramName));
        sb.AppendLine();
        sb.AppendLine(string.Format("            Closable = {0};", BoolStr(templatedDoc.IsClosable)));
        sb.AppendLine(string.Format("            Disposable = {0};", BoolStr(templatedDoc.IsDisposable)));
        sb.AppendLine(string.Format("            Dragable = {0};", BoolStr(templatedDoc.IsDraggable)));
        sb.AppendLine(string.Format("            Resizable = {0};", BoolStr(templatedDoc.IsResizable)));
        sb.AppendLine();

        bool emitMarkers = plan?.EffectiveTemplate.Layout.EffectiveEmitCSharpMarkerComments ?? true;

        foreach (var page in templatedDoc.Pages.OrderBy(p => p.PageNumber))
        {
            sb.AppendLine(string.Format("            AddPage({0});", page.PageNumber));
            foreach (var el in page.Elements.SelectMany(GumpDocument.FlattenElement))
            {
                string? line = GenerateElementLine(el);
                if (line is null) continue;

                if (emitMarkers && el.TemplateInfo is not null && !string.IsNullOrEmpty(el.TemplateInfo.ComponentId))
                {
                    line += string.Format(" // [GumpForge:Template={0},Part={1}]",
                        el.TemplateInfo.TemplateId, el.TemplateInfo.ComponentId);
                }

                sb.AppendLine("            " + line);
            }
            sb.AppendLine();
        }

        sb.AppendLine("        }");
        sb.AppendLine();

        // OnResponse
        sb.AppendLine("        public override void OnResponse(NetState sender, RelayInfo info)");
        sb.AppendLine("        {");
        sb.AppendLine("            Mobile from = sender.Mobile;");
        sb.AppendLine("            if (from == null || m_Target == null || m_Target.Deleted)");
        sb.AppendLine("                return;");
        sb.AppendLine();
        sb.AppendLine("            switch (info.ButtonID)");
        sb.AppendLine("            {");
        sb.AppendLine("                case 0:");
        sb.AppendLine("                    return;");

        var replyButtons = templatedDoc.GetAllElements()
            .OfType<GumpButton>()
            .Where(b => b.ButtonType == GumpButtonType.Reply && b.ButtonId != 0)
            .GroupBy(b => b.ButtonId)
            .Select(g => g.First())
            .OrderBy(b => b.ButtonId)
            .ToList();

        foreach (var btn in replyButtons)
        {
            sb.AppendLine(string.Format("                case {0}: // {1}", btn.ButtonId, btn.Name));
            if (snippetByButtonId.TryGetValue(btn.ButtonId, out var customSnippet))
            {
                foreach (var sLine in customSnippet.Split('\n'))
                    sb.AppendLine("                    " + sLine.TrimEnd('\r'));
            }
            else if (isSpellbook && btn.ButtonId >= 100 && btn.ButtonId < 164)
            {
                int spellIdx = btn.ButtonId - 100;
                sb.AppendLine(string.Format("                    Spell spell_{0} = SpellRegistry.NewSpell({0}, from, null);", spellIdx));
                sb.AppendLine(string.Format("                    if (spell_{0} != null) spell_{0}.Cast();", spellIdx));
            }
            else
            {
                sb.AppendLine(string.Format("                    // TODO: Handle '{0}'", btn.Name));
            }
            sb.AppendLine("                    break;");
        }

        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");

        var hookSb = new StringBuilder();
        hookSb.AppendLine(string.Format("// Optional hook to wire {0} into {1}.cs:", gumpClassName, itemClass));
        hookSb.AppendLine("public override void OnDoubleClick(Mobile from)");
        hookSb.AppendLine("{");
        hookSb.AppendLine("    if (!IsChildOf(from.Backpack) && !from.InRange(GetWorldLocation(), 2))");
        hookSb.AppendLine("    {");
        hookSb.AppendLine("        from.SendLocalizedMessage(500446); // That is too far away.");
        hookSb.AppendLine("        return;");
        hookSb.AppendLine("    }");
        hookSb.AppendLine();
        hookSb.AppendLine(string.Format("    from.CloseGump(typeof({0}));", gumpClassName));
        hookSb.AppendLine(string.Format("    from.SendGump(new {0}(from, this));", gumpClassName));
        hookSb.AppendLine("}");

        return new CompanionGumpScaffoldResult
        {
            GumpClassName = gumpClassName,
            SuggestedFileName = gumpClassName + ".cs",
            GumpSourceCode = sb.ToString(),
            OnDoubleClickHookSnippet = hookSb.ToString()
        };
    }

    private static string? GenerateElementLine(GumpElement el) => el switch
    {
        GumpBackground bg => string.Format("AddBackground({0}, {1}, {2}, {3}, {4});", bg.X, bg.Y, bg.Width, bg.Height, bg.GumpId),
        GumpImage img when img.Hue != 0 => string.Format("AddImage({0}, {1}, {2}, {3});", img.X, img.Y, img.GumpId, img.Hue),
        GumpImage img => string.Format("AddImage({0}, {1}, {2});", img.X, img.Y, img.GumpId),
        GumpImageTiled t => string.Format("AddImageTiled({0}, {1}, {2}, {3}, {4});", t.X, t.Y, t.Width, t.Height, t.GumpId),
        GumpAlphaRegion a => string.Format("AddAlphaRegion({0}, {1}, {2}, {3});", a.X, a.Y, a.Width, a.Height),
        GumpButton b => string.Format("AddButton({0}, {1}, {2}, {3}, {4}, GumpButtonType.{5}, {6});", b.X, b.Y, b.NormalId, b.PressedId, b.ButtonId, b.ButtonType, b.Param),
        GumpCheck c => string.Format("AddCheck({0}, {1}, {2}, {3}, {4}, {5});", c.X, c.Y, c.InactiveId, c.ActiveId, BoolStr(c.InitialState), c.SwitchId),
        GumpRadio r => string.Format("AddRadio({0}, {1}, {2}, {3}, {4}, {5});", r.X, r.Y, r.InactiveId, r.ActiveId, BoolStr(r.InitialState), r.SwitchId),
        GumpLabel l => string.Format("AddLabel({0}, {1}, {2}, @\"{3}\");", l.X, l.Y, l.Hue, Escape(l.Text)),
        GumpLabelCropped lc => string.Format("AddLabelCropped({0}, {1}, {2}, {3}, {4}, @\"{5}\");", lc.X, lc.Y, lc.Width, lc.Height, lc.Hue, Escape(lc.Text)),
        GumpHtml h => string.Format("AddHtml({0}, {1}, {2}, {3}, @\"{4}\", {5}, {6});", h.X, h.Y, h.Width, h.Height, Escape(h.Text), BoolStr(h.HasBackground), BoolStr(h.HasScrollbar)),
        GumpHtmlLocalized hl => string.Format("AddHtmlLocalized({0}, {1}, {2}, {3}, {4}, {5}, {6});", hl.X, hl.Y, hl.Width, hl.Height, hl.ClilocId, BoolStr(hl.HasBackground), BoolStr(hl.HasScrollbar)),
        GumpTextEntry te => string.Format("AddTextEntry({0}, {1}, {2}, {3}, {4}, {5}, @\"{6}\");", te.X, te.Y, te.Width, te.Height, te.Hue, te.EntryId, Escape(te.InitialText)),
        GumpItem it when it.Hue != 0 => string.Format("AddItem({0}, {1}, {2}, {3});", it.X, it.Y, it.ItemId, it.Hue),
        GumpItem it => string.Format("AddItem({0}, {1}, {2});", it.X, it.Y, it.ItemId),
        GumpTooltip tt => string.Format("AddTooltip({0});", tt.ClilocId),
        _ => null
    };

    private static string BoolStr(bool v) => v ? "true" : "false";
    private static string Escape(string s) => (s ?? string.Empty).Replace("\"", "\"\"");
}
