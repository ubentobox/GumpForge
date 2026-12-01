using GumpForge.Core.Models;
using GumpForge.Core.Serialization;
using GumpForge.Formats.Hues;
using GumpForge.Parsers;
using GumpForge.ScriptAnalysis;

namespace GumpForge.Core.Tests;

public class GumpPipelineTests
{
    [Fact]
    public void ServUoParser_ParsesAdminGumpControlFlow_SwitchForHelpersAndHexFormat()
    {
        const string adminGumpSource = @"
using System;
using Server;
using Server.Gumps;

namespace Server.Gumps
{
    public enum AdminGumpPage
    {
        Information_General,
        Administer_WorldBuilding,
        Clients
    }

    public class AdminGump : Gump
    {
        private Mobile m_From;
        private AdminGumpPage m_PageType;
        private const int LabelColor = 0x7FFF;
        private const int SelectedColor = 0x421F;
        private const int LabelColor32 = 0xFFFFFF;
        private const int SelectedColor32 = 0x8080FF;
        private const int LabelHue = 0x480;

        public string Center( string text )
        {
            return String.Format( ""<CENTER>{0}</CENTER>"", text );
        }

        public string Color( string text, int color )
        {
            return String.Format( ""<BASEFONT COLOR=#{0:X6}>{1}</BASEFONT>"", color, text );
        }

        public void AddPageButton( int x, int y, int buttonID, string text, AdminGumpPage page )
        {
            bool isSelection = ( m_PageType == page );
            AddButton( x, y - 1, isSelection ? 4006 : 4005, 4007, buttonID, GumpButtonType.Reply, 0 );
            AddHtml( x + 35, y, 200, 20, Color( text, isSelection ? SelectedColor32 : LabelColor32 ), false, false );
        }

        public void AddBlackAlpha( int x, int y, int width, int height )
        {
            AddImageTiled( x, y, width, height, 2624 );
            AddAlphaRegion( x, y, width, height );
        }

        private static string[] m_AccessLevelStrings = new string[]
        {
            ""Player"", ""Counselor"", ""GameMaster"", ""Seer"", ""Administrator""
        };

        public AdminGump( Mobile from, AdminGumpPage pageType, int listPage ) : base( 50, 40 )
        {
            m_From = from;
            m_PageType = pageType;

            AddPage( 0 );
            AddBackground( 0, 0, 420, 440, 5054 );
            AddBlackAlpha( 10, 10, 170, 100 );
            AddBlackAlpha( 190, 10, 220, 100 );

            AddPageButton( 10, 10, 1, ""INFORMATION"", AdminGumpPage.Information_General );
            AddPageButton( 10, 30, 2, ""ADMINISTER"", AdminGumpPage.Administer_WorldBuilding );
            AddPageButton( 10, 50, 3, ""CLIENT LIST"", AdminGumpPage.Clients );

            switch ( pageType )
            {
                case AdminGumpPage.Information_General:
                {
                    int y = 130;
                    for ( int i = 0; i < 4; ++i )
                    {
                        AddLabel( 20, y, LabelHue, m_AccessLevelStrings[i] );
                        y += 20;
                    }
                    break;
                }
                case AdminGumpPage.Administer_WorldBuilding:
                {
                    AddHtml( 200, 130, 200, 20, Color( Center( ""World Building"" ), LabelColor32 ), false, false );
                    break;
                }
            }
        }
    }
}";

        var parser = new ServUoParser();
        var result = parser.Parse(adminGumpSource);

        Assert.NotNull(result.Document);
        Assert.Empty(result.Errors);

        var elements = result.Document!.GetAllElements().ToList();
        // Should have Background + 2*(ImageTiled + AlphaRegion) + 3*(Button + Html) + 4 Labels = 15 elements!
        Assert.Equal(15, elements.Count);

        var htmlElements = elements.OfType<GumpHtml>().ToList();
        Assert.Equal(3, htmlElements.Count);
        Assert.Equal("<BASEFONT COLOR=#8080FF>INFORMATION</BASEFONT>", htmlElements[0].Text);
        Assert.Equal("<BASEFONT COLOR=#FFFFFF>ADMINISTER</BASEFONT>", htmlElements[1].Text);

        var labels = elements.OfType<GumpLabel>().ToList();
        Assert.Equal(4, labels.Count);
        Assert.Equal("Player", labels[0].Text);
        Assert.Equal(130, labels[0].Y);
        Assert.Equal("Counselor", labels[1].Text);
        Assert.Equal(150, labels[1].Y);
        Assert.Equal("GameMaster", labels[2].Text);
        Assert.Equal(170, labels[2].Y);
        Assert.Equal("Seer", labels[3].Text);
        Assert.Equal(190, labels[3].Y);
    }

    [Fact]
    public void ServUoParser_SwitchesBranchWhenEnumVariableChanged()
    {
        const string source = @"
using Server.Gumps;
public enum PageMode { Alpha, Beta }
public class ModeGump : Gump
{
    public ModeGump(PageMode mode) : base(0, 0)
    {
        switch (mode)
        {
            case PageMode.Alpha:
                AddLabel(10, 10, 0, ""Alpha Mode"");
                break;
            case PageMode.Beta:
                AddLabel(20, 40, 1152, ""Beta Mode"");
                break;
        }
    }
}";

        var parser = new ServUoParser();
        parser.EvaluationContext["mode"] = "Beta";
        var result = parser.Parse(source);

        Assert.NotNull(result.Document);
        var labels = result.Document!.GetAllElements().OfType<GumpLabel>().ToList();
        Assert.Single(labels);
        Assert.Equal("Beta Mode", labels[0].Text);
        Assert.Equal(20, labels[0].X);
        Assert.Equal(40, labels[0].Y);
        Assert.Equal(1152, labels[0].Hue);
    }

    [Fact]
    public void RoslynGumpAnalyzer_ExtractsEnumValuesAndAvoidsMockDefault()
    {
        const string source = @"
using Server;
using Server.Gumps;

public enum CustomTab { Overview, Inventory, Quests }

public class CustomQuestGump : Gump
{
    public CustomQuestGump(Mobile from, CustomTab tab) : base(50, 50)
    {
        AddBackground(0, 0, 300, 200, 9270);
        switch (tab)
        {
            case CustomTab.Overview:
                AddLabel(20, 20, 0, from.Name);
                break;
        }
    }
}";

        var analyzer = new RoslynGumpAnalyzer();
        var gumps = analyzer.AnalyzeSource(source);

        Assert.Single(gumps);
        var gump = gumps[0];
        Assert.Equal(2, gump.Variables.Count);
        Assert.DoesNotContain(gump.Variables, v => v.DefaultValue == "(mock)");

        var tabVar = gump.Variables.First(v => v.Name == "tab");
        Assert.Equal(VariableKind.Enum, tabVar.Kind);
        Assert.Equal(new[] { "Overview", "Inventory", "Quests" }, tabVar.EnumValues);
        Assert.Equal("Overview", tabVar.DefaultValue);
    }

    [Fact]
    public void ServUoParser_SynthesizesSpellbookGumpWhenNoServerAvailable()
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

        var parser = new ServUoParser();
        parser.EvaluationContext["Content"] = "0x05"; // Clumsy (bit 0) + Feeblemind (bit 2)
        var result = parser.Parse(spellbookSource);

        Assert.NotNull(result.Document);
        var allElements = result.Document!.GetAllElements().ToList();
        Assert.Contains(allElements.OfType<GumpImage>(), img => img.GumpId == 2220);
        Assert.Contains(allElements.OfType<GumpLabel>(), lbl => lbl.Text == "Clumsy");
        Assert.Contains(allElements.OfType<GumpLabel>(), lbl => lbl.Text == "Feeblemind");
        Assert.DoesNotContain(allElements.OfType<GumpLabel>(), lbl => lbl.Text == "Create Food");
    }

    [Fact]
    public void ProjectSerializer_DeserializeGump_HandlesEnvelopeAndTextEntryLimited()
    {
        const string wrappedJson = @"
{
  ""success"": true,
  ""gump"": ""{\""gumpClassName\"":\""LiveGump\"",\""gumpX\"":40,\""gumpY\"":50,\""pages\"":[{\""pageNumber\"":0,\""name\"":\""Page 0\"",\""elements\"":[{\""type\"":\""Background\"",\""name\"":\""Bg_1\"",\""x\"":0,\""y\"":0,\""width\"":320,\""height\"":240,\""properties\"":{\""gumpId\"":5054}},{\""type\"":\""TextEntryLimited\"",\""name\"":\""Entry_1\"",\""x\"":20,\""y\"":60,\""width\"":150,\""height\"":20,\""properties\"":{\""entryId\"":3,\""initialText\"":\""Hello\"",\""hue\"":1152,\""maxLength\"":32}}]}]}""
}";

        var doc = ProjectSerializer.DeserializeGump(wrappedJson);
        Assert.Equal("LiveGump", doc.GumpClassName);
        Assert.Equal(40, doc.GumpX);
        Assert.Equal(50, doc.GumpY);

        var elements = doc.GetAllElements().ToList();
        Assert.Equal(2, elements.Count);
        var bg = Assert.IsType<GumpBackground>(elements[0]);
        Assert.Equal(5054, bg.GumpId);
        Assert.Equal(320, bg.Width);

        var te = Assert.IsType<GumpTextEntry>(elements[1]);
        Assert.Equal(3, te.EntryId);
        Assert.Equal("Hello", te.InitialText);
        Assert.Equal(1152, te.Hue);
        Assert.Equal(32, te.MaxLength);
    }

    [Fact]
    public void HuesReader_IsPartialHue_DetectsBitFlag()
    {
        Assert.True(HuesReader.IsPartialHue(0x8000 | 0x480));
        Assert.False(HuesReader.IsPartialHue(0x480));
    }

    [Fact]
    public void GumpForgeLink_IsValidCSharp4Syntax_ForUltimaAdventuresServer()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string linkPath = Path.Combine(repoRoot, "GumpForgeLink.cs");
        Assert.True(File.Exists(linkPath), $"Expected GumpForgeLink.cs at {linkPath}");

        string code = File.ReadAllText(linkPath);
        var options = new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(Microsoft.CodeAnalysis.CSharp.LanguageVersion.CSharp4);
        var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(code, options, cancellationToken: TestContext.Current.CancellationToken);
        var errors = tree.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();

        Assert.Empty(errors);
    }
}
