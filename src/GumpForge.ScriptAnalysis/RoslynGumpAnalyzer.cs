using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GumpForge.ScriptAnalysis;

/// <summary>
/// Uses Roslyn syntax analysis to extract gump construction details from C# scripts.
/// Discovers: class hierarchy, constructor parameters (including enums), Add* calls
/// across switch/for/if blocks and helper methods, conditional branches, and cross-file references.
/// </summary>
public class RoslynGumpAnalyzer
{
    /// <summary>
    /// Analyzes a single script file and extracts all gump class definitions.
    /// </summary>
    public List<DiscoveredGump> AnalyzeFile(string filePath)
    {
        if (!File.Exists(filePath))
            return [];

        var source = File.ReadAllText(filePath);
        return AnalyzeSource(source, filePath);
    }

    /// <summary>
    /// Analyzes source code and extracts all gump class definitions.
    /// </summary>
    public List<DiscoveredGump> AnalyzeSource(string source, string filePath = "<inline>")
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        var root = tree.GetRoot();
        var results = new List<DiscoveredGump>();

        // Index enums declared in the file
        var enumsByName = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var enumDecl in root.DescendantNodes().OfType<EnumDeclarationSyntax>())
        {
            var members = enumDecl.Members.Select(m => m.Identifier.Text).ToList();
            if (members.Count > 0)
            {
                enumsByName[enumDecl.Identifier.Text] = members;
            }
        }

        // Find all classes that inherit from Gump or BaseGump
        var gumpClasses = root.DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .Where(c => c.BaseList?.Types.Any(t =>
            {
                var typeName = t.Type.ToString();
                return typeName.Contains("Gump") || typeName.Contains("BaseGump");
            }) == true)
            .ToList();

        foreach (var classDecl in gumpClasses)
        {
            var gump = new DiscoveredGump
            {
                FilePath = filePath,
                ClassName = classDecl.Identifier.Text,
                BaseClass = classDecl.BaseList?.Types.FirstOrDefault()?.Type.ToString() ?? "Gump"
            };

            // Extract namespace
            var ns = classDecl.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault();
            if (ns is not null)
                gump.Namespace = ns.Name.ToString();

            // Analyze constructors (prefer primary constructor first so parameters are in canonical order)
            var constructors = classDecl.Members
                .OfType<ConstructorDeclarationSyntax>()
                .OrderByDescending(c => c.Body?.DescendantNodes().Count() ?? 0)
                .ToList();

            foreach (var ctor in constructors)
            {
                foreach (var param in ctor.ParameterList.Parameters)
                {
                    string paramName = param.Identifier.Text;
                    if (gump.Variables.Any(v => v.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    string typeName = param.Type?.ToString().Trim() ?? "object";
                    string cleanType = typeName.Contains('.') ? typeName[(typeName.LastIndexOf('.') + 1)..] : typeName;

                    if (enumsByName.TryGetValue(cleanType, out var enumMembers) && enumMembers.Count > 0)
                    {
                        gump.Variables.Add(new ScriptVariable
                        {
                            Name = paramName,
                            TypeName = typeName,
                            Kind = VariableKind.Enum,
                            EnumValues = enumMembers,
                            DefaultValue = enumMembers[0]
                        });
                    }
                    else
                    {
                        string explicitDefault = param.Default?.Value.ToString().Trim('"', ' ') ?? string.Empty;
                        gump.Variables.Add(new ScriptVariable
                        {
                            Name = paramName,
                            TypeName = typeName,
                            Kind = InferVariableKind(cleanType),
                            DefaultValue = !string.IsNullOrEmpty(explicitDefault)
                                ? explicitDefault
                                : GetDefaultForType(cleanType, paramName)
                        });
                    }
                }

                if (ctor.Body is not null)
                {
                    ExtractGumpCalls(ctor.Body.Statements, gump, null);
                }
            }

            // Also scan helper/layout methods in the class that call Add* methods
            var methods = classDecl.Members.OfType<MethodDeclarationSyntax>().ToList();
            foreach (var method in methods)
            {
                if (method.Body is not null &&
                    method.Body.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(inv => IsGumpApiCall(GetMethodName(inv))))
                {
                    ExtractGumpCalls(method.Body.Statements, gump, null);
                }
            }

            ExtractCrossReferences(classDecl, gump);

            gump.ElementCount = gump.GumpCalls.Count;
            results.Add(gump);
        }

        // If no server Gump classes were found, check for client-rendered item classes (Spellbook, Container, BaseBook)
        if (results.Count == 0)
        {
            var clientClasses = root.DescendantNodes()
                .OfType<ClassDeclarationSyntax>()
                .Where(c =>
                {
                    string cName = c.Identifier.Text;
                    if (cName.Contains("Spellbook", StringComparison.OrdinalIgnoreCase) ||
                        cName.Contains("Container", StringComparison.OrdinalIgnoreCase) ||
                        cName.Equals("BaseBook", StringComparison.OrdinalIgnoreCase))
                        return true;
                    return c.BaseList?.Types.Any(t =>
                    {
                        var bt = t.Type.ToString();
                        return bt.Contains("Spellbook", StringComparison.OrdinalIgnoreCase) ||
                               bt.Contains("Container", StringComparison.OrdinalIgnoreCase) ||
                               bt.Contains("BaseBook", StringComparison.OrdinalIgnoreCase);
                    }) == true;
                })
                .ToList();

            foreach (var classDecl in clientClasses)
            {
                string baseType = classDecl.BaseList?.Types.FirstOrDefault()?.Type.ToString() ?? "Item";
                var gump = new DiscoveredGump
                {
                    FilePath = filePath,
                    ClassName = classDecl.Identifier.Text,
                    BaseClass = $"{baseType} (Client-Synthesized Gump)"
                };

                var ns = classDecl.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault();
                if (ns is not null)
                    gump.Namespace = ns.Name.ToString();

                if (classDecl.Identifier.Text.Contains("Spellbook", StringComparison.OrdinalIgnoreCase) ||
                    baseType.Contains("Spellbook", StringComparison.OrdinalIgnoreCase))
                {
                    gump.Variables.Add(new ScriptVariable
                    {
                        Name = "Content",
                        TypeName = "ulong",
                        Kind = VariableKind.Text,
                        DefaultValue = "0xFFFFFFFFFFFFFFFF"
                    });
                    gump.ElementCount = 68;
                }
                else if (classDecl.Identifier.Text.Contains("Book", StringComparison.OrdinalIgnoreCase) ||
                         baseType.Contains("Book", StringComparison.OrdinalIgnoreCase))
                {
                    gump.Variables.Add(new ScriptVariable
                    {
                        Name = "Title",
                        TypeName = "string",
                        Kind = VariableKind.Text,
                        DefaultValue = classDecl.Identifier.Text
                    });
                    gump.Variables.Add(new ScriptVariable
                    {
                        Name = "Author",
                        TypeName = "string",
                        Kind = VariableKind.Text,
                        DefaultValue = "Scribe"
                    });
                    gump.ElementCount = 12;
                }
                else
                {
                    gump.Variables.Add(new ScriptVariable
                    {
                        Name = "GumpID",
                        TypeName = "int",
                        Kind = VariableKind.Integer,
                        DefaultValue = "60"
                    });
                    gump.ElementCount = 8;
                }

                results.Add(gump);
            }
        }

        return results;
    }

    /// <summary>
    /// Analyzes multiple files and builds a call graph connecting related scripts.
    /// </summary>
    public GumpCallGraph BuildCallGraph(List<string> filePaths)
    {
        var graph = new GumpCallGraph();

        foreach (var path in filePaths)
        {
            var gumps = AnalyzeFile(path);
            foreach (var g in gumps)
            {
                graph.Gumps.Add(g);
            }
        }

        foreach (var gump in graph.Gumps)
        {
            foreach (var refFile in gump.ReferencedFiles.ToList())
            {
                var referenced = graph.Gumps.Where(g =>
                    Path.GetFileName(g.FilePath).Equals(refFile, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                foreach (var r in referenced)
                {
                    if (!graph.Edges.Any(e => e.From == gump.ClassName && e.To == r.ClassName))
                    {
                        graph.Edges.Add(new CallGraphEdge
                        {
                            From = gump.ClassName,
                            To = r.ClassName,
                            Relationship = "references"
                        });
                    }
                }
            }
        }

        return graph;
    }

    // ── Private extraction methods ──────────────────────────────

    private void ExtractGumpCalls(SyntaxList<StatementSyntax> statements,
        DiscoveredGump gump, string? parentCondition)
    {
        foreach (var stmt in statements)
        {
            ExtractFromStatement(stmt, gump, parentCondition);
        }
    }

    private void ExtractFromStatement(StatementSyntax stmt, DiscoveredGump gump, string? parentCondition)
    {
        switch (stmt)
        {
            case BlockSyntax block:
                ExtractGumpCalls(block.Statements, gump, parentCondition);
                break;

            case ExpressionStatementSyntax exprStmt:
                if (exprStmt.Expression is InvocationExpressionSyntax invocation)
                {
                    var methodName = GetMethodName(invocation);
                    if (IsGumpApiCall(methodName))
                    {
                        gump.GumpCalls.Add(new GumpCallInfo
                        {
                            MethodName = methodName,
                            Arguments = invocation.ArgumentList.Arguments
                                .Select(a => a.Expression.ToString()).ToList(),
                            LineNumber = exprStmt.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                            ConditionExpression = parentCondition
                        });
                    }
                }
                break;

            case IfStatementSyntax ifStmt:
            {
                var condition = ifStmt.Condition.ToString();
                var branch = new ConditionalBranch
                {
                    Condition = condition,
                    LineNumber = ifStmt.GetLocation().GetLineSpan().StartLinePosition.Line + 1
                };

                ExtractGumpCallsFromStatement(ifStmt.Statement, branch.TrueBranch, condition);
                ExtractFromStatement(ifStmt.Statement, gump, condition);

                if (ifStmt.Else is not null)
                {
                    ExtractGumpCallsFromStatement(ifStmt.Else.Statement, branch.FalseBranch, $"!({condition})");
                    ExtractFromStatement(ifStmt.Else.Statement, gump, $"!({condition})");
                }

                if (branch.TrueBranch.Count > 0 || branch.FalseBranch.Count > 0)
                    gump.Conditionals.Add(branch);
                break;
            }

            case SwitchStatementSyntax switchStmt:
            {
                string switchExpr = switchStmt.Expression.ToString();
                foreach (var section in switchStmt.Sections)
                {
                    string caseLabel = string.Join(", ", section.Labels.Select(l => l.ToString().TrimEnd(':')));
                    string cond = $"{switchExpr}: {caseLabel}";
                    var branch = new ConditionalBranch
                    {
                        Condition = cond,
                        LineNumber = section.GetLocation().GetLineSpan().StartLinePosition.Line + 1
                    };
                    foreach (var s in section.Statements)
                    {
                        ExtractGumpCallsFromStatement(s, branch.TrueBranch, cond);
                        ExtractFromStatement(s, gump, cond);
                    }
                    if (branch.TrueBranch.Count > 0)
                        gump.Conditionals.Add(branch);
                }
                break;
            }

            case ForStatementSyntax forStmt:
                ExtractFromStatement(forStmt.Statement, gump, $"for ({forStmt.Condition})");
                break;

            case ForEachStatementSyntax foreachStmt:
                ExtractFromStatement(foreachStmt.Statement, gump, $"foreach ({foreachStmt.Expression})");
                break;

            case WhileStatementSyntax whileStmt:
                ExtractFromStatement(whileStmt.Statement, gump, $"while ({whileStmt.Condition})");
                break;
        }
    }

    private void ExtractGumpCallsFromStatement(StatementSyntax statement, List<GumpCallInfo> target, string condition)
    {
        foreach (var invocation in statement.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            var methodName = GetMethodName(invocation);
            if (IsGumpApiCall(methodName))
            {
                target.Add(new GumpCallInfo
                {
                    MethodName = methodName,
                    Arguments = invocation.ArgumentList.Arguments
                        .Select(a => a.Expression.ToString()).ToList(),
                    LineNumber = invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                    ConditionExpression = condition
                });
            }
        }
    }

    private void ExtractCrossReferences(ClassDeclarationSyntax classDecl, DiscoveredGump gump)
    {
        var objectCreations = classDecl.DescendantNodes()
            .OfType<ObjectCreationExpressionSyntax>()
            .Where(o => o.Type.ToString().Contains("Gump"))
            .ToList();

        foreach (var creation in objectCreations)
        {
            var typeName = creation.Type.ToString();
            if (typeName != gump.ClassName)
                gump.ReferencedFiles.Add(typeName + ".cs");
        }

        var memberAccess = classDecl.DescendantNodes()
            .OfType<MemberAccessExpressionSyntax>()
            .Where(m => m.Expression is IdentifierNameSyntax id &&
                         char.IsUpper(id.Identifier.Text[0]) &&
                         id.Identifier.Text != gump.ClassName)
            .Select(m => ((IdentifierNameSyntax)m.Expression).Identifier.Text)
            .Distinct()
            .ToList();

        foreach (var name in memberAccess)
        {
            if (!IsSystemType(name))
                gump.ReferencedFiles.Add(name + ".cs");
        }
    }

    private static string GetMethodName(InvocationExpressionSyntax invocation)
    {
        return invocation.Expression switch
        {
            IdentifierNameSyntax id => id.Identifier.Text,
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.Text,
            _ => invocation.Expression.ToString()
        };
    }

    private static bool IsGumpApiCall(string methodName)
    {
        return methodName is "AddPage" or "AddGroup" or "AddBackground" or "AddResizeGump"
            or "AddImage" or "AddGumpPicture" or "AddSpriteImage" or "AddImageTiled"
            or "AddAlphaRegion" or "AddButton" or "AddImageTiledButton" or "AddCheck"
            or "AddRadio" or "AddLabel" or "AddLabelCropped" or "AddHtml"
            or "AddHtmlLocalized" or "AddTextEntry" or "AddTextEntryLimited"
            or "AddItem" or "AddItemProperty" or "AddTooltip";
    }

    private static bool IsSystemType(string name)
    {
        return name is "Console" or "Math" or "String" or "Convert" or "Int32"
            or "Boolean" or "List" or "Dictionary" or "Array" or "Enum"
            or "Object" or "Type" or "DateTime" or "TimeSpan" or "Guid"
            or "Path" or "File" or "Directory" or "Environment"
            or "Task" or "Thread" or "Timer" or "Debug" or "Trace";
    }

    private static VariableKind InferVariableKind(string typeName)
    {
        return typeName.ToLowerInvariant() switch
        {
            "int" or "int32" or "uint" or "long" or "ulong" or "short" or "ushort" or "byte"
                or "double" or "float" or "decimal" => VariableKind.Integer,
            "bool" or "boolean" => VariableKind.Boolean,
            "string" => VariableKind.Text,
            _ => VariableKind.Object
        };
    }

    private static string GetDefaultForType(string typeName, string paramName)
    {
        string lowerType = typeName.ToLowerInvariant();
        string lowerName = paramName.ToLowerInvariant();

        return lowerType switch
        {
            "int" or "int32" or "uint" or "long" or "ulong" or "short" or "ushort" or "byte" => "0",
            "double" or "float" or "decimal" => "0.0",
            "bool" or "boolean" => "false",
            "string" => "",
            _ when lowerType.Contains("mobile") || lowerType.Contains("player") || lowerName is "from" or "owner" or "beholder" => "Player",
            _ when lowerType.Contains("item") || lowerType.Contains("book") || lowerName.Contains("item") => "Item",
            _ => "null"
        };
    }
}

/// <summary>
/// Represents the call graph between multiple gump scripts.
/// </summary>
public class GumpCallGraph
{
    public List<DiscoveredGump> Gumps { get; set; } = [];
    public List<CallGraphEdge> Edges { get; set; } = [];
}

public class CallGraphEdge
{
    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
    public string Relationship { get; set; } = string.Empty;
}
