using GumpForge.Core.Commands;
using GumpForge.Core.Models;
using GumpForge.Core.Serialization;
using GumpForge.Core.Services;
using GumpForge.Parsers;
using GumpForge.ScriptAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace GumpForge.Core.Tests;

public class TemplateSystemTests
{
    [Fact]
    public void TemplateInheritance_MergesParentAndChildAndGuardsCycles()
    {
        var baseTpl = new GumpStyleTemplate
        {
            Id = "base-dark",
            Name = "Base Dark",
            Slots = new TemplateStyleSlots
            {
                PrimaryBackgroundId = 9270,
                TitleLabelHue = 0x480,
                BodyLabelHue = 1152,
                CloseButton = new ButtonArtPair(4017, 4019)
            },
            IdRemaps = [new GumpIdRemapRule { ElementKind = "Image", SourceId = 500, TargetId = 600, Name = "ParentRemap" }],
            AddedComponents = [new TemplateAddedComponent { ComponentId = "close-btn", Name = "Base Close", NormalId = 4017, PressedId = 4019 }]
        };

        var childTpl = new GumpStyleTemplate
        {
            Id = "spellbook-dark",
            Name = "Spellbook Dark",
            ParentTemplateId = "base-dark",
            Slots = new TemplateStyleSlots
            {
                TitleLabelHue = 0x35, // overrides parent
                SmallActionButton = new ButtonArtPair(2117, 2118)
            },
            IdRemaps = [new GumpIdRemapRule { ElementKind = "Image", SourceId = 500, TargetId = 700, Name = "ChildOverride" }],
            AddedComponents =
            [
                new TemplateAddedComponent { ComponentId = "close-btn", Name = "Child Close", NormalId = 241, PressedId = 242 },
                new TemplateAddedComponent { ComponentId = "help-btn", Name = "Help", NormalId = 4011, PressedId = 4013 }
            ]
        };

        // Deliberate cycle on baseTpl to verify cycle protection
        baseTpl.ParentTemplateId = "spellbook-dark";

        var lookup = new Dictionary<string, GumpStyleTemplate>(StringComparer.OrdinalIgnoreCase)
        {
            [baseTpl.Id] = baseTpl,
            [childTpl.Id] = childTpl
        };

        var eff = childTpl.ResolveEffective(lookup);

        Assert.Equal(9270, eff.Slots.PrimaryBackgroundId); // inherited
        Assert.Equal(1152, eff.Slots.BodyLabelHue);        // inherited
        Assert.Equal(0x35, eff.Slots.TitleLabelHue);       // overridden by child
        Assert.Equal(2117, eff.Slots.SmallActionButton?.NormalId);
        Assert.Single(eff.IdRemaps);
        Assert.Equal(700, eff.IdRemaps[0].TargetId);       // child remap overrode parent remap
        Assert.Equal(2, eff.AddedComponents.Count);
        Assert.Equal(241, eff.AddedComponents.First(c => c.ComponentId == "close-btn").NormalId);
    }

    [Fact]
    public async Task TemplateSerializer_RoundTripsAllTemplateProperties()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "GumpForge_TplTests_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var starters = TemplateSerializer.CreateStarterTemplates();
            var spellTpl = starters.First(t => t.Id == "uo-enhanced-spellbook");
            var savedPath = await TemplateSerializer.SaveAsync(spellTpl, tempDir);

            Assert.True(File.Exists(savedPath));
            var loaded = await TemplateSerializer.LoadAsync(savedPath);
            Assert.NotNull(loaded);
            Assert.Equal("uo-enhanced-spellbook", loaded!.Id);
            Assert.Equal("uo-dark-stone", loaded.ParentTemplateId);
            Assert.Equal(2117, loaded.Slots.SmallActionButton?.NormalId);
            Assert.Equal(4, loaded.AddedComponents.Count);
            Assert.Equal(42, loaded.Layout.ExpandBottom);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void TemplateEngine_AppliesRemapsHeuristicsOptOutAndUndoableCommit()
    {
        var doc = new GumpDocument { GumpClassName = "VendorGump", CanvasWidth = 400, CanvasHeight = 320 };
        var p0 = doc.GetOrCreatePage(0);
        var bg = new GumpBackground { X = 0, Y = 0, Width = 360, Height = 280, GumpId = 9200, Name = "Bg" };
        var title = new GumpLabel { X = 20, Y = 14, Width = 140, Height = 20, Hue = 0, Text = "Vendor", Name = "Title" };
        var body = new GumpLabel { X = 20, Y = 120, Width = 140, Height = 20, Hue = 0, Text = "Buy Item", Name = "ItemLbl" };
        var okBtn = new GumpButton { X = 40, Y = 230, Width = 30, Height = 22, NormalId = 4005, PressedId = 4007, ButtonId = 1, ButtonType = GumpButtonType.Reply, Name = "OkBtn" };
        var closeBtn = new GumpButton { X = 280, Y = 230, Width = 30, Height = 22, NormalId = 4017, PressedId = 4019, ButtonId = 0, ButtonType = GumpButtonType.Reply, Name = "CloseBtn" };
        var customImg = new GumpImage { X = 180, Y = 80, Width = 40, Height = 40, GumpId = 5555, Name = "Banner" };
        p0.Elements.Add(bg);
        p0.Elements.Add(title);
        p0.Elements.Add(body);
        p0.Elements.Add(okBtn);
        p0.Elements.Add(closeBtn);
        p0.Elements.Add(customImg);

        var tpl = new GumpStyleTemplate
        {
            Id = "shard-gold",
            Name = "Shard Gold",
            Slots = new TemplateStyleSlots
            {
                PrimaryBackgroundId = 9270,
                PrimaryActionButton = new ButtonArtPair(247, 248),
                CloseButton = new ButtonArtPair(241, 242),
                TitleLabelHue = 0x35,
                BodyLabelHue = 1152
            },
            IdRemaps = [new GumpIdRemapRule { ElementKind = "Image", SourceId = 5555, TargetId = 5560, Name = "BannerSwap" }],
            AddedComponents =
            [
                new TemplateAddedComponent
                {
                    ComponentId = "extra-btn",
                    Name = "Extra Action",
                    Kind = TemplateAddedElementKind.Button,
                    Anchor = TemplateAnchor.BottomLeft,
                    OffsetX = 16,
                    OffsetY = -30,
                    NormalId = 4011,
                    PressedId = 4013,
                    PreferredButtonId = 1, // Collides with okBtn (ButtonId=1) → should auto-allocate 2!
                    ButtonType = GumpButtonType.Reply
                }
            ]
        };

        var plan = TemplateEngine.CreatePlan(doc, tpl, getAssetDimensions: id => id == 247 ? (68, 22) : (30, 22));

        // Opt out of Body Labels via element click toggle
        Assert.True(plan.ToggleElementOptOut(body.Id));
        var preview = TemplateEngine.BuildPreview(plan);

        Assert.Contains(body.Id, preview.OptedOutElementIds);
        var previewBody = preview.PreviewDocument.GetAllElements().OfType<GumpLabel>().First(l => l.Id == body.Id);
        Assert.Equal(0, previewBody.Hue); // opted out!

        var previewBg = preview.PreviewDocument.GetAllElements().OfType<GumpBackground>().First(b => b.Id == bg.Id);
        Assert.Equal(9270, previewBg.GumpId);

        // Center-preserving swap: okBtn grew from 30w to 68w → X shifted left by (30-68)/2 = -19 → 40 - 19 = 21
        var previewOk = preview.PreviewDocument.GetAllElements().OfType<GumpButton>().First(b => b.Id == okBtn.Id);
        Assert.Equal(247, previewOk.NormalId);
        Assert.Equal(21, previewOk.X);

        // Collision avoidance: added button asked for ButtonId=1 (taken), must get 2!
        var addedBtn = preview.PreviewDocument.GetAllElements().OfType<GumpButton>()
            .First(b => b.TemplateInfo?.ComponentId == "extra-btn");
        Assert.Equal(2, addedBtn.ButtonId);

        // Atomic UndoStack commit + Undo
        var undo = new UndoStack();
        var cmd = TemplateEngine.CreateCommitCommand(doc, plan);
        undo.Execute(cmd);

        Assert.Equal(9270, bg.GumpId);
        Assert.Equal(0x35, title.Hue);
        Assert.Equal(0, body.Hue); // stayed opted out
        Assert.Equal(5560, customImg.GumpId);
        Assert.Equal("shard-gold", doc.AppliedTemplateId);
        Assert.Contains(doc.GetAllElements(), e => e.TemplateInfo?.ComponentId == "extra-btn");

        undo.Undo();
        Assert.Equal(9200, bg.GumpId);
        Assert.Equal(0, title.Hue);
        Assert.Equal(5555, customImg.GumpId);
        Assert.Null(doc.AppliedTemplateId);
        Assert.DoesNotContain(doc.GetAllElements(), e => e.TemplateInfo?.ComponentId == "extra-btn");
    }

    [Fact]
    public void TemplateEngine_ReApplyingUpdatedTemplate_UpdatesInjectedPartWithoutDuplication()
    {
        var doc = new GumpDocument { GumpClassName = "TestGump" };
        doc.GetOrCreatePage(0).Elements.Add(new GumpBackground { X = 0, Y = 0, Width = 300, Height = 200, GumpId = 9200 });

        var tpl = new GumpStyleTemplate
        {
            Id = "theme-v1",
            Name = "Theme",
            AddedComponents =
            [
                new TemplateAddedComponent
                {
                    ComponentId = "top-close",
                    Name = "Close",
                    Kind = TemplateAddedElementKind.Button,
                    Anchor = TemplateAnchor.TopRight,
                    OffsetX = -35, OffsetY = 10,
                    NormalId = 4017, PressedId = 4019, PreferredButtonId = 0
                }
            ]
        };

        var undo = new UndoStack();
        var plan1 = TemplateEngine.CreatePlan(doc, tpl);
        undo.Execute(TemplateEngine.CreateCommitCommand(doc, plan1));
        Assert.Single(doc.GetAllElements().OfType<GumpButton>());

        // Now modify the template's button art and re-apply
        tpl.AddedComponents[0].NormalId = 241;
        tpl.AddedComponents[0].PressedId = 242;

        var plan2 = TemplateEngine.CreatePlan(doc, tpl);
        Assert.Contains(plan2.Changes, c => c.Kind == TemplateChangeKind.UpdateInjectedElement);
        Assert.DoesNotContain(plan2.Changes, c => c.Kind == TemplateChangeKind.AddElement);

        undo.Execute(TemplateEngine.CreateCommitCommand(doc, plan2));
        var buttons = doc.GetAllElements().OfType<GumpButton>().ToList();
        Assert.Single(buttons); // No duplication!
        Assert.Equal(241, buttons[0].NormalId);
        Assert.Equal(242, buttons[0].PressedId);
    }

    [Fact]
    public void RoslynScriptPatcher_PatchesLiteralsConstsLoopsAndOnResponseSafely()
    {
        const string source = @"using System;
using Server;
using Server.Gumps;
using Server.Network;

namespace Server.Gumps
{
    public class SampleShardGump : Gump
    {
        private const int BgArt = 0x23F0;

        public SampleShardGump(Mobile from, bool highlight) : base(50, 50)
        {
            Closable = true;
            AddPage(0);
            AddBackground(0, 0, 360, 280, BgArt);
            AddLabel(20, 15, 0, ""Shard Menu"");

            for (int i = 0; i < 3; i++)
            {
                AddButton(20, 60 + i * 25, 2103, 2104, 10 + i, GumpButtonType.Reply, 0);
                AddLabel(45, 58 + i * 25, 0, ""Row "" + i);
            }

            AddButton(300, 230, highlight ? 4006 : 4005, 4007, 99, GumpButtonType.Reply, 0);
        }

        public override void OnResponse(NetState sender, RelayInfo info)
        {
            Mobile from = sender.Mobile;
            switch (info.ButtonID)
            {
                case 0:
                    return;
            }
        }
    }
}";

        var parser = new ServUoParser { SourceFilePath = "SampleShardGump.cs" };
        var parsed = parser.Parse(source);
        Assert.NotNull(parsed.Document);
        var doc = parsed.Document!;

        // Verify provenance: loop buttons flagged as loop, dynamic ternary button flagged as dynamic
        var buttons = doc.GetAllElements().OfType<GumpButton>().ToList();
        Assert.Equal(4, buttons.Count);
        Assert.True(buttons[0].SourceInfo!.IsLoopGenerated);
        Assert.Equal(buttons[0].SourceInfo!.CallSiteId, buttons[1].SourceInfo!.CallSiteId);
        Assert.True(buttons[3].SourceInfo!.HasDynamicArtId);

        var tpl = new GumpStyleTemplate
        {
            Id = "uniform-dark",
            Name = "Uniform Dark",
            Slots = new TemplateStyleSlots
            {
                PrimaryBackgroundId = 0x2436,
                SmallActionButton = new ButtonArtPair(2117, 2118),
                PrimaryActionButton = new ButtonArtPair(4008, 4009),
                TitleLabelHue = 0x35,
                BodyLabelHue = 1152
            },
            AddedComponents =
            [
                new TemplateAddedComponent
                {
                    ComponentId = "help-btn",
                    Name = "Help Button",
                    Kind = TemplateAddedElementKind.Button,
                    Anchor = TemplateAnchor.TopRight,
                    OffsetX = -38, OffsetY = 12,
                    NormalId = 4011, PressedId = 4013,
                    PreferredButtonId = 500,
                    ButtonType = GumpButtonType.Reply,
                    OnResponseSnippet = "from.SendMessage(\"Help opened.\");"
                }
            ]
        };

        var plan = TemplateEngine.CreatePlan(doc, tpl);

        // Dynamic button change must be opted out by default for safety!
        var dynChange = plan.Changes.First(c => c.TargetElementId == buttons[3].Id);
        Assert.True(dynChange.HasDynamicWarning);
        Assert.False(dynChange.IsEnabled);

        var patch = RoslynScriptPatcher.PatchSource(source, plan, "SampleShardGump.cs");
        Assert.True(patch.Success);
        Assert.True(patch.HasChanges);
        Assert.Contains("private const int BgArt = 0x2436;", patch.PatchedSource); // hex const preserved & updated!
        Assert.Contains("AddButton(20, 60 + i * 25, 2117, 2118, 10 + i, GumpButtonType.Reply, 0);", patch.PatchedSource); // loop expr preserved!
        Assert.Contains("highlight ? 4006 : 4005", patch.PatchedSource); // dynamic expression untouched!
        Assert.Contains("// [GumpForge:AppliedTemplate=uniform-dark]", patch.PatchedSource);
        Assert.Contains("// [GumpForge:Template=uniform-dark,Part=help-btn]", patch.PatchedSource);
        Assert.Contains("case 500:", patch.PatchedSource);
        Assert.Contains("from.SendMessage(\"Help opened.\");", patch.PatchedSource);

        // Verify patched C# has ZERO syntax errors!
        var ct = TestContext.Current.CancellationToken;
        var syntaxTree = CSharpSyntaxTree.ParseText(patch.PatchedSource, cancellationToken: ct);
        var syntaxErrors = syntaxTree.GetDiagnostics(ct).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Empty(syntaxErrors);

        // Re-parsing patched C# must detect AppliedTemplateId and Part marker!
        var reparsed = new ServUoParser { SourceFilePath = "SampleShardGump.cs" }.Parse(patch.PatchedSource);
        Assert.Equal("uniform-dark", reparsed.Document!.AppliedTemplateId);
        Assert.Contains(reparsed.Document.GetAllElements(), e => e.TemplateInfo?.ComponentId == "help-btn");
    }

    [Fact]
    public void RoslynScriptPatcher_SkipsPartialLoopOptOutWithWarning()
    {
        const string source = @"
using Server.Gumps;
public class LoopGump : Gump
{
    public LoopGump() : base(0, 0)
    {
        AddPage(0);
        for (int i = 0; i < 3; i++)
        {
            AddButton(10, 10 + i * 20, 2103, 2104, 1 + i, GumpButtonType.Reply, 0);
        }
    }
}";
        var doc = new ServUoParser().Parse(source).Document!;
        var tpl = new GumpStyleTemplate
        {
            Id = "t1",
            Name = "T1",
            Slots = new TemplateStyleSlots { SmallActionButton = new ButtonArtPair(2117, 2118) }
        };

        var plan = TemplateEngine.CreatePlan(doc, tpl);
        var loopButtons = doc.GetAllElements().OfType<GumpButton>().ToList();

        // Opt out ONLY 1 of the 3 loop iterations
        plan.ToggleElementOptOut(loopButtons[0].Id, toggleLoopTogether: false);

        var patch = RoslynScriptPatcher.PatchSource(source, plan, "LoopGump.cs");
        Assert.NotEmpty(patch.Warnings);
        Assert.Contains("2103, 2104", patch.PatchedSource); // Guardrail kept loop intact!
    }

    [Fact]
    public void SpellbookClientItem_TriggersCompanionScaffold_InValidCSharp4()
    {
        const string spellbookSource = @"
using Server;
namespace Server.Items
{
    public class Spellbook : Item
    {
        public ulong Content { get; set; }
    }
}";
        var parser = new ServUoParser { SourceFilePath = "Spellbook.cs" };
        parser.EvaluationContext["Content"] = "0x0F"; // 4 spells
        var doc = parser.Parse(spellbookSource).Document!;

        Assert.True(doc.IsClientSynthesized);

        var starters = TemplateSerializer.CreateStarterTemplates();
        var lookup = starters.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        var sbTemplate = lookup["uo-enhanced-spellbook"];

        var plan = TemplateEngine.CreatePlan(doc, sbTemplate, lookup);
        var patch = RoslynScriptPatcher.PatchSource(spellbookSource, plan, "Spellbook.cs");
        Assert.True(patch.RequiresCompanionScaffold);

        var preview = TemplateEngine.BuildPreview(plan);
        var scaffold = CompanionGumpScaffolder.Generate(preview.PreviewDocument, plan);

        Assert.Equal("SpellbookGump", scaffold.GumpClassName);
        Assert.Contains("public class SpellbookGump : Gump", scaffold.GumpSourceCode);
        Assert.Contains("Spellbook help requested.", scaffold.GumpSourceCode);
        Assert.Contains("public override void OnDoubleClick(Mobile from)", scaffold.OnDoubleClickHookSnippet);

        // Must compile as strict C# 4.0 for Ultima-Adventures / RunUO!
        var ct = TestContext.Current.CancellationToken;
        var parseOpts = new CSharpParseOptions(LanguageVersion.CSharp4);
        var tree = CSharpSyntaxTree.ParseText(scaffold.GumpSourceCode, parseOpts, cancellationToken: ct);
        var errors = tree.GetDiagnostics(ct).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Empty(errors);
    }

    [Fact]
    public void TemplateExtractor_ExtractsStyleAndComponentAnchorsCleanly()
    {
        var doc = GumpTemplateLibrary.GetTemplates().First(t => t.Name == "Settings Panel").CreateDocument();
        var extracted = TemplateExtractor.ExtractFromDocument(doc, "Settings Extracted");

        Assert.Equal(9200, extracted.Slots.PrimaryBackgroundId);
        Assert.Equal(4005, extracted.Slots.PrimaryActionButton?.NormalId);
        Assert.Equal(210, extracted.Slots.Checkbox?.InactiveId);
        Assert.Equal(0x480, extracted.Slots.TitleLabelHue);

        var sample = TemplateExtractor.CreateSampleDocument(extracted);
        Assert.NotEmpty(sample.GetAllElements());
        Assert.Equal(extracted.Id, sample.AppliedTemplateId);
    }

    [Fact]
    public async Task DeployWithBackupAsync_CreatesBackupWithoutOverwritingOriginalBak()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "GumpForge_BakTest_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var scriptPath = Path.Combine(tempDir, "MyGump.cs");
            await File.WriteAllTextAsync(scriptPath, "// v1", ct);

            var bak1 = await RoslynScriptPatcher.DeployWithBackupAsync(scriptPath, "// v2");
            Assert.Equal(scriptPath + ".bak", bak1);
            Assert.Equal("// v1", await File.ReadAllTextAsync(bak1, ct));
            Assert.Equal("// v2", await File.ReadAllTextAsync(scriptPath, ct));

            var bak2 = await RoslynScriptPatcher.DeployWithBackupAsync(scriptPath, "// v3");
            Assert.NotEqual(bak1, bak2);
            Assert.Equal("// v1", await File.ReadAllTextAsync(bak1, ct)); // Original .bak untouched!
            Assert.Equal("// v2", await File.ReadAllTextAsync(bak2, ct));
            Assert.Equal("// v3", await File.ReadAllTextAsync(scriptPath, ct));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ServUoParser_TargetClassName_ParsesSelectedNestedOrSecondGumpClass()
    {
        const string source = @"
using Server;
using Server.Gumps;
namespace Server.Items
{
    public class MagicStone : Item
    {
        public class EmptyBaseGump : Gump
        {
            public EmptyBaseGump() : base(0, 0) { }
        }

        public class StoneActionGump : Gump
        {
            public StoneActionGump(Mobile from) : base(50, 50)
            {
                AddPage(0);
                AddBackground(0, 0, 320, 220, 9270);
                AddPage(1);
                AddLabel(20, 20, 1152, ""Magic Stone"");
                AddButton(20, 160, 4005, 4007, 1, GumpButtonType.Reply, 0);
            }
        }
    }
}";
        var parser = new ServUoParser { TargetClassName = "StoneActionGump" };
        var res = parser.Parse(source);
        Assert.NotNull(res.Document);
        Assert.Equal("StoneActionGump", res.Document!.GumpClassName);
        Assert.Equal(3, res.Document.GetAllElements().Count());
        Assert.Contains(res.Document.Pages, p => p.PageNumber == 1 && p.Elements.Count == 2);
    }

    [Fact]
    public void ServUoParser_FallbackLayoutMethod_ParsesCustomNonConstructorLayoutMethod()
    {
        const string source = @"
using Server.Gumps;
public class CustomLayoutGump : Gump
{
    public CustomLayoutGump() : base(25, 25)
    {
        // Constructor delegates via virtual/event hook outside constructor body
    }

    protected void DrawCustomMenu()
    {
        AddPage(0);
        AddBackground(0, 0, 400, 300, 9200);
        AddLabel(30, 20, 0x480, ""Custom Layout"");
    }
}";
        var parser = new ServUoParser { TargetClassName = "CustomLayoutGump" };
        var res = parser.Parse(source);
        Assert.NotNull(res.Document);
        Assert.Equal(2, res.Document!.GetAllElements().Count());
    }
}
