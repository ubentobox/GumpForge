using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using GumpForge.Core.Models;
using System.Globalization;
using System.Text;

namespace GumpForge.Parsers;

/// <summary>
/// Parses C# Gump classes (ServUO / RunUO / ModernUO) into a GumpDocument
/// using the Roslyn syntax tree API, with full support for control flow
/// (if/else, switch, for/foreach/while), helper method inlining, class
/// constants/fields/enums, and arithmetic/bitwise expression evaluation.
/// </summary>
public class ServUoParser : IGumpCodeParser
{
    private const int MaxLoopIterations = 128;
    private const int MaxRecursionDepth = 16;

    public string TargetName => "ServUO";

    public bool CanParse(string source) =>
        source.Contains(": Gump", StringComparison.Ordinal) ||
        source.Contains(": BaseGump", StringComparison.Ordinal) ||
        source.Contains("AddBackground(", StringComparison.Ordinal) ||
        source.Contains("AddImage(", StringComparison.Ordinal) ||
        source.Contains("AddLabel(", StringComparison.Ordinal) ||
        source.Contains("AddHtml(", StringComparison.Ordinal) ||
        source.Contains("AddButton(", StringComparison.Ordinal) ||
        source.Contains("Spellbook", StringComparison.OrdinalIgnoreCase) ||
        source.Contains("Container", StringComparison.OrdinalIgnoreCase);

    public Dictionary<string, string> EvaluationContext { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Optional path to the source .cs file being parsed (stored on GumpDocument and ElementSourceProvenance).</summary>
    public string? SourceFilePath { get; set; }

    /// <summary>Optional target class name when a file declares multiple gump classes (e.g. from Script Analyzer).</summary>
    public string? TargetClassName { get; set; }

    private readonly Dictionary<string, List<MethodDeclarationSyntax>> _classMethods = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _enumFirstMemberByType = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _simpleConstNames = new(StringComparer.OrdinalIgnoreCase);

    private int _currentPage;
    private int _currentRadioGroup;
    private int _recursionDepth;
    private int _loopDepth;
    private bool _shouldBreak;
    private bool _shouldReturn;
    private InvocationExpressionSyntax? _activeInvocation;
    private string? _activeMethodName;

    public ParseResult Parse(string sourceCode)
    {
        var result = new ParseResult();
        _currentPage = 0;
        _currentRadioGroup = 0;
        _recursionDepth = 0;
        _loopDepth = 0;
        _shouldBreak = false;
        _shouldReturn = false;
        _simpleConstNames.Clear();

        try
        {
            // Sanitize any "(mock)" entries in EvaluationContext before parsing
            var keys = EvaluationContext.Keys.ToList();
            foreach (var k in keys)
            {
                if (string.Equals(EvaluationContext[k], "(mock)", StringComparison.OrdinalIgnoreCase))
                {
                    EvaluationContext.Remove(k);
                }
            }

            var tree = CSharpSyntaxTree.ParseText(sourceCode);
            var root = tree.GetCompilationUnitRoot();

            // 1. Index all enums in the file so enum values and default members resolve
            _enumFirstMemberByType.Clear();
            foreach (var enumDecl in root.DescendantNodes().OfType<EnumDeclarationSyntax>())
            {
                string enumName = enumDecl.Identifier.Text;
                int nextVal = 0;
                bool first = true;

                foreach (var member in enumDecl.Members)
                {
                    string memberName = member.Identifier.Text;
                    if (member.EqualsValue is not null)
                    {
                        var explicitVal = ResolveValueAsInt(member.EqualsValue.Value);
                        if (explicitVal.HasValue)
                            nextVal = explicitVal.Value;
                    }

                    string fullRef = $"{enumName}.{memberName}";
                    EvaluationContext.TryAdd(fullRef, nextVal.ToString(CultureInfo.InvariantCulture));
                    EvaluationContext.TryAdd(memberName, nextVal.ToString(CultureInfo.InvariantCulture));

                    if (first)
                    {
                        _enumFirstMemberByType[enumName] = fullRef;
                        first = false;
                    }

                    nextVal++;
                }
            }

            // 2. Find the Gump class declaration (honoring TargetClassName when specified)
            var allClasses = root.DescendantNodes()
                .OfType<ClassDeclarationSyntax>()
                .ToList();

            ClassDeclarationSyntax? classDecl = null;
            if (!string.IsNullOrWhiteSpace(TargetClassName))
            {
                classDecl = allClasses.FirstOrDefault(c =>
                    c.Identifier.Text.Equals(TargetClassName, StringComparison.OrdinalIgnoreCase));
            }

            classDecl ??= allClasses
                .Where(c => c.BaseList?.Types.Any(t => t.ToString().Contains("Gump")) == true)
                .OrderByDescending(c => CountGumpApiCalls(c))
                .FirstOrDefault();

            classDecl ??= allClasses
                .OrderByDescending(c => CountGumpApiCalls(c))
                .FirstOrDefault();

            if (classDecl is null)
            {
                result.Errors.Add(new ParseDiagnostic
                {
                    Message = "No class inheriting from Gump found.",
                    Line = 1, Column = 1
                });
                return result;
            }

            var doc = new GumpDocument
            {
                GumpClassName = classDecl.Identifier.Text,
                SourceScriptPath = SourceFilePath
            };

            // Detect GumpForge applied-template comment marker on the class or file
            var appliedMatch = System.Text.RegularExpressions.Regex.Match(
                sourceCode,
                @"//\s*\[GumpForge:AppliedTemplate=([^,\]]+)\]",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (appliedMatch.Success)
            {
                doc.AppliedTemplateId = appliedMatch.Groups[1].Value.Trim();
            }

            // 3. Index all class methods (supporting overloads by parameter count)
            _classMethods.Clear();
            foreach (var member in classDecl.Members.OfType<MethodDeclarationSyntax>())
            {
                string name = member.Identifier.Text;
                if (!_classMethods.TryGetValue(name, out var list))
                {
                    list = [];
                    _classMethods[name] = list;
                }
                list.Add(member);
            }

            // 4. Scan class-level constants, static/instance fields, and properties
            foreach (var field in classDecl.Members.OfType<FieldDeclarationSyntax>())
            {
                bool isConst = field.Modifiers.Any(m => m.IsKind(SyntaxKind.ConstKeyword));
                foreach (var variable in field.Declaration.Variables)
                {
                    string fieldName = variable.Identifier.Text;
                    if (variable.Initializer is not null)
                    {
                        if (isConst && IsSimpleLiteralOrConstExpression(variable.Initializer.Value))
                            _simpleConstNames.Add(fieldName);
                        RegisterVariableInitializer(fieldName, variable.Initializer.Value);
                    }
                }
            }

            foreach (var prop in classDecl.Members.OfType<PropertyDeclarationSyntax>())
            {
                string propName = prop.Identifier.Text;
                if (prop.Initializer is not null)
                {
                    RegisterVariableInitializer(propName, prop.Initializer.Value);
                }
                else if (prop.ExpressionBody is not null)
                {
                    var val = ResolveExpressionValue(prop.ExpressionBody.Expression);
                    if (val is not null && !EvaluationContext.ContainsKey(propName))
                        EvaluationContext[propName] = val;
                }
            }

            // Extract namespace
            var namespaceDecl = classDecl.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault();
            if (namespaceDecl is not null)
                doc.Namespace = namespaceDecl.Name.ToString();

            // 5. Find the primary constructor (prefer the one with the largest body, or resolve : this(...) chaining)
            var constructors = classDecl.Members.OfType<ConstructorDeclarationSyntax>().ToList();
            var constructor = SelectBestConstructor(constructors);

            if (constructor is not null)
            {
                ExecuteConstructor(constructor, constructors, doc, result);
            }

            // If no elements were produced by the constructor, check common layout methods first
            if (!doc.GetAllElements().Any())
            {
                foreach (var candidateName in new[]
                {
                    "Build", "BuildGump", "AddGumpLayout", "AddLayout", "Initialize", "Init",
                    "Compile", "CreateGump", "DrawGump", "Render", "Setup", "Refresh", "Populate", "Display"
                })
                {
                    if (_classMethods.TryGetValue(candidateName, out var methods) && methods.Count > 0)
                    {
                        foreach (var m in methods.OrderByDescending(x => CountGumpApiCalls(x)))
                        {
                            if (m.Body is null) continue;
                            ParseStatements(m.Body.Statements, doc, result);
                            if (doc.GetAllElements().Any())
                                break;
                        }
                        if (doc.GetAllElements().Any())
                            break;
                    }
                }
            }

            // Fallback: scan any non-OnResponse method in the class that invokes Add* gump APIs
            if (!doc.GetAllElements().Any())
            {
                var layoutMethods = classDecl.Members
                    .OfType<MethodDeclarationSyntax>()
                    .Where(m => m.Body is not null &&
                                !m.Identifier.Text.Equals("OnResponse", StringComparison.OrdinalIgnoreCase) &&
                                CountGumpApiCalls(m) > 0)
                    .OrderByDescending(m => CountGumpApiCalls(m))
                    .ToList();

                foreach (var method in layoutMethods)
                {
                    _shouldReturn = false;
                    ParseStatements(method.Body!.Statements, doc, result);
                }
            }

            // Fallback: if this class inherits from another gump class in the same file, run its layout
            if (!doc.GetAllElements().Any() && classDecl.BaseList is not null)
            {
                foreach (var bt in classDecl.BaseList.Types)
                {
                    string baseName = bt.Type.ToString().Split('.').Last().Trim();
                    var baseDecl = allClasses.FirstOrDefault(c =>
                        c != classDecl && c.Identifier.Text.Equals(baseName, StringComparison.OrdinalIgnoreCase));
                    if (baseDecl is null) continue;

                    var baseCtors = baseDecl.Members.OfType<ConstructorDeclarationSyntax>().ToList();
                    var baseCtor = SelectBestConstructor(baseCtors);
                    if (baseCtor is not null)
                        ExecuteConstructor(baseCtor, baseCtors, doc, result);

                    if (!doc.GetAllElements().Any())
                    {
                        foreach (var bm in baseDecl.Members.OfType<MethodDeclarationSyntax>()
                                     .Where(m => m.Body is not null &&
                                                 !m.Identifier.Text.Equals("OnResponse", StringComparison.OrdinalIgnoreCase) &&
                                                 CountGumpApiCalls(m) > 0))
                        {
                            _shouldReturn = false;
                            ParseStatements(bm.Body!.Statements, doc, result);
                        }
                    }

                    if (doc.GetAllElements().Any())
                        break;
                }
            }

            // If still no elements, check if this is a client-rendered item class (Spellbook, Container, BaseBook) and synthesize its gump
            if (!doc.GetAllElements().Any())
            {
                TrySynthesizeClientGump(classDecl, doc);
            }

            AutoFitCanvas(doc);
            result.Document = doc;
        }
        catch (Exception ex)
        {
            result.Errors.Add(new ParseDiagnostic
            {
                Message = $"Parse error: {ex.Message}",
                Line = 1, Column = 1
            });
        }

        return result;
    }

    private static readonly HashSet<string> KnownGumpApiMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "AddBackground", "AddImage", "AddImageTiled", "AddImageTiledButton", "AddButton",
        "AddLabel", "AddLabelCropped", "AddHtml", "AddHtmlLocalized", "AddTextEntry",
        "AddTextEntryLimited", "AddAlphaRegion", "AddCheck", "AddRadio", "AddItem",
        "AddItemProperty", "AddPage", "AddGroup", "AddTooltip"
    };

    private static int CountGumpApiCalls(SyntaxNode node)
    {
        int count = 0;
        foreach (var inv in node.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var name = GetMethodName(inv);
            if (name is not null && KnownGumpApiMethods.Contains(name))
                count++;
        }
        return count;
    }

    private static ConstructorDeclarationSyntax? SelectBestConstructor(List<ConstructorDeclarationSyntax> constructors)
    {
        if (constructors.Count == 0) return null;
        if (constructors.Count == 1) return constructors[0];

        // Prefer the constructor containing the most direct gump Add* calls, then largest body
        return constructors
            .OrderByDescending(c => c.Body is null ? 0 : CountGumpApiCalls(c.Body))
            .ThenByDescending(c => c.Body?.DescendantNodes().Count() ?? 0)
            .First();
    }

    private void ExecuteConstructor(
        ConstructorDeclarationSyntax constructor,
        List<ConstructorDeclarationSyntax> allConstructors,
        GumpDocument doc,
        ParseResult result)
    {
        // Bind constructor formal parameters to defaults if not already in EvaluationContext
        BindConstructorParameters(constructor);

        // Handle constructor initializer (: base(x, y) or : this(...))
        if (constructor.Initializer is not null)
        {
            var initArgs = constructor.Initializer.ArgumentList.Arguments;
            if (constructor.Initializer.IsKind(SyntaxKind.BaseConstructorInitializer))
            {
                if (initArgs.Count >= 2)
                {
                    doc.GumpX = ResolveValueAsInt(initArgs[0].Expression) ?? 100;
                    doc.GumpY = ResolveValueAsInt(initArgs[1].Expression) ?? 100;
                }
            }
            else if (constructor.Initializer.IsKind(SyntaxKind.ThisConstructorInitializer))
            {
                var targetCtor = allConstructors
                    .FirstOrDefault(c => c != constructor && c.ParameterList.Parameters.Count == initArgs.Count);
                if (targetCtor is not null)
                {
                    for (int i = 0; i < targetCtor.ParameterList.Parameters.Count && i < initArgs.Count; i++)
                    {
                        string targetParam = targetCtor.ParameterList.Parameters[i].Identifier.Text;
                        string? argVal = ResolveExpressionValue(initArgs[i].Expression);
                        if (argVal is not null && !EvaluationContext.ContainsKey(targetParam))
                            EvaluationContext[targetParam] = argVal;
                    }
                    ExecuteConstructor(targetCtor, allConstructors, doc, result);
                }
            }
        }

        _shouldReturn = false;
        ParseStatements(constructor.Body?.Statements ?? [], doc, result);
        _shouldReturn = false;
    }

    private void BindConstructorParameters(ConstructorDeclarationSyntax constructor)
    {
        foreach (var p in constructor.ParameterList.Parameters)
        {
            string pName = p.Identifier.Text;
            string typeName = p.Type?.ToString().Trim() ?? string.Empty;

            if (EvaluationContext.TryGetValue(pName, out var existing))
            {
                // If user passed an enum member name like "Information_General", resolve its numeric/canonical value if needed
                if (EvaluationContext.TryGetValue(existing, out var mappedEnumVal))
                {
                    EvaluationContext[pName] = mappedEnumVal;
                }
                else if (EvaluationContext.TryGetValue($"{typeName}.{existing}", out var qualifiedEnumVal))
                {
                    EvaluationContext[pName] = qualifiedEnumVal;
                }
                continue;
            }

            if (p.Default is not null)
            {
                var defVal = ResolveExpressionValue(p.Default.Value);
                if (defVal is not null)
                {
                    EvaluationContext[pName] = defVal;
                    continue;
                }
            }

            if (_enumFirstMemberByType.TryGetValue(typeName, out var firstEnumMember))
            {
                EvaluationContext[pName] = EvaluationContext.TryGetValue(firstEnumMember, out var enumInt)
                    ? enumInt
                    : firstEnumMember;
            }
            else if (typeName.Equals("int", StringComparison.OrdinalIgnoreCase) ||
                     typeName.Equals("uint", StringComparison.OrdinalIgnoreCase) ||
                     typeName.Equals("short", StringComparison.OrdinalIgnoreCase) ||
                     typeName.Equals("byte", StringComparison.OrdinalIgnoreCase) ||
                     typeName.Equals("long", StringComparison.OrdinalIgnoreCase) ||
                     typeName.Equals("ulong", StringComparison.OrdinalIgnoreCase) ||
                     typeName.Equals("double", StringComparison.OrdinalIgnoreCase))
            {
                EvaluationContext[pName] = "0";
            }
            else if (typeName.Equals("bool", StringComparison.OrdinalIgnoreCase))
            {
                EvaluationContext[pName] = "false";
            }
            else if (typeName.Equals("string", StringComparison.OrdinalIgnoreCase))
            {
                EvaluationContext[pName] = string.Empty;
            }
            else
            {
                EvaluationContext[pName] = "null";
            }
        }
    }

    private void RegisterVariableInitializer(string varName, ExpressionSyntax initExpr)
    {
        // Extract array elements if initialized with array creation or collection initializer
        var initializer = initExpr switch
        {
            ArrayCreationExpressionSyntax arrCreation => arrCreation.Initializer,
            ImplicitArrayCreationExpressionSyntax implicitArr => implicitArr.Initializer,
            InitializerExpressionSyntax init => init,
            _ => null
        };

        if (initializer is not null)
        {
            int count = initializer.Expressions.Count;
            EvaluationContext[$"{varName}.Length"] = count.ToString(CultureInfo.InvariantCulture);
            EvaluationContext[$"{varName}.Count"] = count.ToString(CultureInfo.InvariantCulture);
            for (int i = 0; i < count; i++)
            {
                var elemVal = ResolveExpressionValue(initializer.Expressions[i]);
                if (elemVal is not null)
                {
                    EvaluationContext[$"{varName}[{i}]"] = elemVal;
                }
            }
            return;
        }

        var val = ResolveExpressionValue(initExpr);
        if (val is not null && !EvaluationContext.ContainsKey(varName))
        {
            EvaluationContext[varName] = val;
        }
    }

    private void ParseStatements(SyntaxList<StatementSyntax> statements, GumpDocument doc, ParseResult result)
    {
        foreach (var statement in statements)
        {
            if (_shouldBreak || _shouldReturn)
                break;

            ParseSingleStatement(statement, doc, result);
        }
    }

    private void ParseSingleStatement(StatementSyntax statement, GumpDocument doc, ParseResult result)
    {
        if (_shouldBreak || _shouldReturn)
            return;

        switch (statement)
        {
            case BlockSyntax block:
                ParseStatements(block.Statements, doc, result);
                break;

            case ReturnStatementSyntax:
                _shouldReturn = true;
                break;

            case BreakStatementSyntax:
                _shouldBreak = true;
                break;

            case LocalDeclarationStatementSyntax localDecl:
                ExecuteLocalDeclaration(localDecl.Declaration);
                break;

            case ExpressionStatementSyntax exprStmt:
                ExecuteExpressionStatement(exprStmt.Expression, doc, result);
                break;

            case IfStatementSyntax ifStmt:
                ExecuteIfStatement(ifStmt, doc, result);
                break;

            case SwitchStatementSyntax switchStmt:
                ExecuteSwitchStatement(switchStmt, doc, result);
                break;

            case ForStatementSyntax forStmt:
                ExecuteForStatement(forStmt, doc, result);
                break;

            case ForEachStatementSyntax forEachStmt:
                ExecuteForEachStatement(forEachStmt, doc, result);
                break;

            case WhileStatementSyntax whileStmt:
                ExecuteWhileStatement(whileStmt, doc, result);
                break;
        }
    }

    private void ExecuteLocalDeclaration(VariableDeclarationSyntax declaration)
    {
        foreach (var variable in declaration.Variables)
        {
            var varName = variable.Identifier.Text;
            if (variable.Initializer is not null)
            {
                RegisterVariableInitializerForLocal(varName, variable.Initializer.Value);
            }
            else if (!EvaluationContext.ContainsKey(varName))
            {
                EvaluationContext[varName] = "0";
            }
        }
    }

    private void RegisterVariableInitializerForLocal(string varName, ExpressionSyntax initExpr)
    {
        var initializer = initExpr switch
        {
            ArrayCreationExpressionSyntax arrCreation => arrCreation.Initializer,
            ImplicitArrayCreationExpressionSyntax implicitArr => implicitArr.Initializer,
            InitializerExpressionSyntax init => init,
            _ => null
        };

        if (initializer is not null)
        {
            int count = initializer.Expressions.Count;
            EvaluationContext[$"{varName}.Length"] = count.ToString(CultureInfo.InvariantCulture);
            EvaluationContext[$"{varName}.Count"] = count.ToString(CultureInfo.InvariantCulture);
            for (int i = 0; i < count; i++)
            {
                var elemVal = ResolveExpressionValue(initializer.Expressions[i]);
                if (elemVal is not null)
                    EvaluationContext[$"{varName}[{i}]"] = elemVal;
            }
            return;
        }

        var val = ResolveExpressionValue(initExpr);
        if (val is not null)
        {
            EvaluationContext[varName] = val;
        }
    }

    private void ExecuteIfStatement(IfStatementSyntax ifStmt, GumpDocument doc, ParseResult result)
    {
        if (EvaluateCondition(ifStmt.Condition))
        {
            ParseSingleStatement(ifStmt.Statement, doc, result);
        }
        else if (ifStmt.Else is not null)
        {
            ParseSingleStatement(ifStmt.Else.Statement, doc, result);
        }
    }

    private void ExecuteSwitchStatement(SwitchStatementSyntax switchStmt, GumpDocument doc, ParseResult result)
    {
        int? switchInt = ResolveValueAsInt(switchStmt.Expression);
        string? switchStr = ResolveValueAsString(switchStmt.Expression);

        SwitchSectionSyntax? matchedSection = null;
        SwitchSectionSyntax? defaultSection = null;

        foreach (var section in switchStmt.Sections)
        {
            foreach (var label in section.Labels)
            {
                if (label is DefaultSwitchLabelSyntax)
                {
                    defaultSection = section;
                }
                else if (label is CaseSwitchLabelSyntax caseLabel)
                {
                    int? caseInt = ResolveValueAsInt(caseLabel.Value);
                    if (switchInt.HasValue && caseInt.HasValue && switchInt.Value == caseInt.Value)
                    {
                        matchedSection = section;
                        break;
                    }

                    string? caseStr = ResolveValueAsString(caseLabel.Value);
                    if (SwitchLabelsMatch(switchStr, caseStr))
                    {
                        matchedSection = section;
                        break;
                    }
                }
            }

            if (matchedSection is not null)
                break;
        }

        matchedSection ??= defaultSection;

        // If no section matched and there is no default (or default only breaks), pick the first non-empty case
        if (matchedSection is null || IsEmptyBreakSection(matchedSection))
        {
            var firstNonEmpty = switchStmt.Sections.FirstOrDefault(s => !IsEmptyBreakSection(s));
            if (firstNonEmpty is not null)
                matchedSection = firstNonEmpty;
        }

        if (matchedSection is not null)
        {
            bool prevBreak = _shouldBreak;
            _shouldBreak = false;
            ParseStatements(matchedSection.Statements, doc, result);
            _shouldBreak = prevBreak;
        }
    }

    private static bool IsEmptyBreakSection(SwitchSectionSyntax section)
    {
        return section.Statements.All(s => s is BreakStatementSyntax or ReturnStatementSyntax);
    }

    private bool SwitchLabelsMatch(string? switchVal, string? caseVal)
    {
        if (string.IsNullOrEmpty(switchVal) || string.IsNullOrEmpty(caseVal))
            return false;

        if (string.Equals(switchVal, caseVal, StringComparison.OrdinalIgnoreCase))
            return true;

        // Compare unqualified enum member names (e.g. "AdminGumpPage.Information_General" vs "Information_General")
        string sShort = switchVal.Contains('.') ? switchVal[(switchVal.LastIndexOf('.') + 1)..] : switchVal;
        string cShort = caseVal.Contains('.') ? caseVal[(caseVal.LastIndexOf('.') + 1)..] : caseVal;
        if (string.Equals(sShort, cShort, StringComparison.OrdinalIgnoreCase))
            return true;

        if (EvaluationContext.TryGetValue(switchVal, out var sMapped) &&
            EvaluationContext.TryGetValue(caseVal, out var cMapped) &&
            string.Equals(sMapped, cMapped, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private void ExecuteForStatement(ForStatementSyntax forStmt, GumpDocument doc, ParseResult result)
    {
        if (forStmt.Declaration is not null)
        {
            ExecuteLocalDeclaration(forStmt.Declaration);
        }

        foreach (var init in forStmt.Initializers)
        {
            ExecuteExpressionStatement(init, doc, result);
        }

        int iterations = 0;
        bool prevBreak = _shouldBreak;
        _shouldBreak = false;
        _loopDepth++;

        try
        {
            while (iterations < MaxLoopIterations && !_shouldReturn)
            {
                if (forStmt.Condition is not null && !EvaluateCondition(forStmt.Condition))
                    break;

                ParseSingleStatement(forStmt.Statement, doc, result);
                if (_shouldBreak || _shouldReturn)
                    break;

                foreach (var inc in forStmt.Incrementors)
                {
                    ExecuteExpressionStatement(inc, doc, result);
                }

                iterations++;
            }
        }
        finally
        {
            _loopDepth--;
            _shouldBreak = prevBreak;
        }
    }

    private void ExecuteForEachStatement(ForEachStatementSyntax forEachStmt, GumpDocument doc, ParseResult result)
    {
        string varName = forEachStmt.Identifier.Text;
        string collName = forEachStmt.Expression.ToString().Replace("this.", "").Trim();

        int count = 0;
        if (EvaluationContext.TryGetValue($"{collName}.Length", out var lenStr) && int.TryParse(lenStr, out int parsedLen))
            count = Math.Min(parsedLen, MaxLoopIterations);
        else if (EvaluationContext.TryGetValue($"{collName}.Count", out var cntStr) && int.TryParse(cntStr, out int parsedCnt))
            count = Math.Min(parsedCnt, MaxLoopIterations);

        bool prevBreak = _shouldBreak;
        _shouldBreak = false;
        _loopDepth++;

        try
        {
            for (int i = 0; i < count && !_shouldReturn; i++)
            {
                if (EvaluationContext.TryGetValue($"{collName}[{i}]", out var elemVal))
                    EvaluationContext[varName] = elemVal;
                else
                    EvaluationContext[varName] = i.ToString(CultureInfo.InvariantCulture);

                ParseSingleStatement(forEachStmt.Statement, doc, result);
                if (_shouldBreak || _shouldReturn)
                    break;
            }
        }
        finally
        {
            _loopDepth--;
            _shouldBreak = prevBreak;
        }
    }

    private void ExecuteWhileStatement(WhileStatementSyntax whileStmt, GumpDocument doc, ParseResult result)
    {
        int iterations = 0;
        bool prevBreak = _shouldBreak;
        _shouldBreak = false;
        _loopDepth++;

        try
        {
            while (iterations < MaxLoopIterations && !_shouldReturn && EvaluateCondition(whileStmt.Condition))
            {
                ParseSingleStatement(whileStmt.Statement, doc, result);
                if (_shouldBreak || _shouldReturn)
                    break;
                iterations++;
            }
        }
        finally
        {
            _loopDepth--;
            _shouldBreak = prevBreak;
        }
    }

    private void ExecuteExpressionStatement(ExpressionSyntax expression, GumpDocument doc, ParseResult result)
    {
        if (expression is InvocationExpressionSyntax invocation)
        {
            var methodName = GetMethodName(invocation);
            var args = invocation.ArgumentList.Arguments;
            var lineSpan = invocation.GetLocation().GetLineSpan();
            int line = lineSpan.StartLinePosition.Line + 1;

            var prevInvocation = _activeInvocation;
            var prevMethodName = _activeMethodName;
            _activeInvocation = invocation;
            _activeMethodName = methodName;

            try
            {
                switch (methodName)
                {
                    case "AddPage":
                        if (args.Count >= 1)
                        {
                            _currentPage = ResolveValueAsInt(args[0].Expression) ?? 0;
                            doc.GetOrCreatePage(_currentPage);
                        }
                        break;

                    case "AddGroup":
                        if (args.Count >= 1)
                        {
                            _currentRadioGroup = ResolveValueAsInt(args[0].Expression) ?? 0;
                        }
                        break;

                    case "AddBackground":
                    case "AddResizeGump":
                        if (args.Count >= 5)
                        {
                            int gumpId = Arg(args, 4);
                            AddToPage(doc, _currentPage, new GumpBackground
                            {
                                X = Arg(args, 0), Y = Arg(args, 1),
                                Width = Arg(args, 2), Height = Arg(args, 3),
                                GumpId = gumpId,
                                Name = $"Background_{gumpId:X}"
                            });
                        }
                        break;

                    case "AddImage":
                    case "AddGumpPicture":
                    case "AddSpriteImage":
                        if (args.Count >= 3)
                        {
                            int gumpId = Arg(args, 2);
                            var img = new GumpImage
                            {
                                X = Arg(args, 0), Y = Arg(args, 1),
                                GumpId = gumpId,
                                Width = 44, Height = 44,
                                Name = $"Image_{gumpId:X}"
                            };
                            if (args.Count >= 4 && methodName != "AddSpriteImage")
                                img.Hue = Arg(args, 3);
                            AddToPage(doc, _currentPage, img);
                        }
                        break;

                    case "AddImageTiled":
                        if (args.Count >= 5)
                        {
                            int gumpId = Arg(args, 4);
                            AddToPage(doc, _currentPage, new GumpImageTiled
                            {
                                X = Arg(args, 0), Y = Arg(args, 1),
                                Width = Arg(args, 2), Height = Arg(args, 3),
                                GumpId = gumpId,
                                Name = $"TiledImage_{gumpId:X}"
                            });
                        }
                        break;

                    case "AddAlphaRegion":
                        if (args.Count >= 4)
                        {
                            AddToPage(doc, _currentPage, new GumpAlphaRegion
                            {
                                X = Arg(args, 0), Y = Arg(args, 1),
                                Width = Arg(args, 2), Height = Arg(args, 3),
                                Name = "AlphaRegion"
                            });
                        }
                        break;

                    case "AddButton":
                        if (args.Count >= 5)
                        {
                            int btnId = Arg(args, 4);
                            AddToPage(doc, _currentPage, new GumpButton
                            {
                                X = Arg(args, 0), Y = Arg(args, 1),
                                NormalId = Arg(args, 2), PressedId = Arg(args, 3),
                                ButtonId = btnId,
                                ButtonType = args.Count >= 6 ? ParseButtonType(args, 5) : GumpButtonType.Reply,
                                Param = args.Count >= 7 ? Arg(args, 6) : 0,
                                Width = 40, Height = 40,
                                Name = $"Button_{btnId}"
                            });
                        }
                        break;

                    case "AddImageTiledButton":
                        if (args.Count >= 11)
                        {
                            int bx = Arg(args, 0);
                            int by = Arg(args, 1);
                            int normalId = Arg(args, 2);
                            int pressedId = Arg(args, 3);
                            int btnId = Arg(args, 4);
                            var btnType = ParseButtonType(args, 5);
                            int param = Arg(args, 6);
                            int itemId = Arg(args, 7);
                            int hue = Arg(args, 8);
                            int w = Arg(args, 9);
                            int h = Arg(args, 10);

                            AddToPage(doc, _currentPage, new GumpButton
                            {
                                X = bx, Y = by,
                                NormalId = normalId, PressedId = pressedId,
                                ButtonId = btnId, ButtonType = btnType, Param = param,
                                Width = w > 0 ? w : 40, Height = h > 0 ? h : 40,
                                Name = $"Button_{btnId}"
                            });
                            if (itemId > 0)
                            {
                                AddToPage(doc, _currentPage, new GumpItem
                                {
                                    X = bx, Y = by,
                                    ItemId = itemId, Hue = hue,
                                    Width = 44, Height = 44,
                                    Name = $"Item_{itemId:X}"
                                });
                            }
                        }
                        break;

                    case "AddCheck":
                        if (args.Count >= 6)
                        {
                            int switchId = Arg(args, 5);
                            AddToPage(doc, _currentPage, new GumpCheck
                            {
                                X = Arg(args, 0), Y = Arg(args, 1),
                                InactiveId = Arg(args, 2), ActiveId = Arg(args, 3),
                                InitialState = ArgBool(args, 4),
                                SwitchId = switchId,
                                Width = 30, Height = 30,
                                Name = $"Check_{switchId}"
                            });
                        }
                        break;

                    case "AddRadio":
                        if (args.Count >= 6)
                        {
                            int switchId = Arg(args, 5);
                            AddToPage(doc, _currentPage, new GumpRadio
                            {
                                X = Arg(args, 0), Y = Arg(args, 1),
                                InactiveId = Arg(args, 2), ActiveId = Arg(args, 3),
                                InitialState = ArgBool(args, 4),
                                SwitchId = switchId,
                                GroupId = _currentRadioGroup,
                                Width = 30, Height = 30,
                                Name = $"Radio_{switchId}"
                            });
                        }
                        break;

                    case "AddLabel":
                        if (args.Count >= 4)
                        {
                            var text = ArgString(args, 3);
                            AddToPage(doc, _currentPage, new GumpLabel
                            {
                                X = Arg(args, 0), Y = Arg(args, 1),
                                Hue = Arg(args, 2),
                                Text = text,
                                Width = Math.Max(text.Length * 7, 20),
                                Height = 18,
                                Name = "Label"
                            });
                        }
                        break;

                    case "AddLabelCropped":
                        if (args.Count >= 6)
                        {
                            AddToPage(doc, _currentPage, new GumpLabelCropped
                            {
                                X = Arg(args, 0), Y = Arg(args, 1),
                                Width = Arg(args, 2), Height = Arg(args, 3),
                                Hue = Arg(args, 4),
                                Text = ArgString(args, 5),
                                Name = "LabelCropped"
                            });
                        }
                        break;

                    case "AddHtml":
                        if (args.Count >= 5)
                        {
                            AddToPage(doc, _currentPage, new GumpHtml
                            {
                                X = Arg(args, 0), Y = Arg(args, 1),
                                Width = Arg(args, 2), Height = Arg(args, 3),
                                Text = ArgString(args, 4),
                                HasBackground = args.Count >= 6 && ArgBool(args, 5),
                                HasScrollbar = args.Count >= 7 && ArgBool(args, 6),
                                Name = "Html"
                            });
                        }
                        break;

                    case "AddHtmlLocalized":
                        if (args.Count >= 5)
                        {
                            int clilocId = Arg(args, 4);
                            var loc = new GumpHtmlLocalized
                            {
                                X = Arg(args, 0), Y = Arg(args, 1),
                                Width = Arg(args, 2), Height = Arg(args, 3),
                                ClilocId = clilocId,
                                Name = $"HtmlLoc_{clilocId}"
                            };
                            if (args.Count == 6)
                            {
                                // Could be (x, y, w, h, number, color) or (x, y, w, h, number, args)
                                int? colorVal = ResolveValueAsInt(args[5].Expression);
                                if (colorVal.HasValue)
                                    loc.Color = colorVal.Value;
                                else
                                    loc.Args = ArgString(args, 5);
                            }
                            else if (args.Count == 7)
                            {
                                loc.HasBackground = ArgBool(args, 5);
                                loc.HasScrollbar = ArgBool(args, 6);
                            }
                            else if (args.Count == 8)
                            {
                                // Either (x, y, w, h, number, color, bg, scroll) or (x, y, w, h, number, args, bg, scroll)
                                int? colorVal = ResolveValueAsInt(args[5].Expression);
                                if (colorVal.HasValue)
                                    loc.Color = colorVal.Value;
                                else
                                    loc.Args = ArgString(args, 5);
                                loc.HasBackground = ArgBool(args, 6);
                                loc.HasScrollbar = ArgBool(args, 7);
                            }
                            else if (args.Count >= 9)
                            {
                                loc.Args = ArgString(args, 5);
                                loc.Color = Arg(args, 6);
                                loc.HasBackground = ArgBool(args, 7);
                                loc.HasScrollbar = ArgBool(args, 8);
                            }
                            AddToPage(doc, _currentPage, loc);
                        }
                        break;

                    case "AddTextEntry":
                    case "AddTextEntryLimited":
                        if (args.Count >= 7)
                        {
                            int entryId = Arg(args, 5);
                            var entry = new GumpTextEntry
                            {
                                X = Arg(args, 0), Y = Arg(args, 1),
                                Width = Arg(args, 2), Height = Arg(args, 3),
                                Hue = Arg(args, 4),
                                EntryId = entryId,
                                InitialText = ArgString(args, 6),
                                Name = $"TextEntry_{entryId}"
                            };
                            if (args.Count >= 8)
                                entry.MaxLength = Arg(args, 7);
                            AddToPage(doc, _currentPage, entry);
                        }
                        break;

                    case "AddItem":
                        if (args.Count >= 3)
                        {
                            int itemId = Arg(args, 2);
                            var item = new GumpItem
                            {
                                X = Arg(args, 0), Y = Arg(args, 1),
                                ItemId = itemId,
                                Width = 44, Height = 44,
                                Name = $"Item_{itemId:X}"
                            };
                            if (args.Count >= 4) item.Hue = Arg(args, 3);
                            AddToPage(doc, _currentPage, item);
                        }
                        break;

                    case "AddTooltip":
                    case "AddItemProperty":
                        if (args.Count >= 1)
                        {
                            int clilocId = Arg(args, 0);
                            AddToPage(doc, _currentPage, new GumpTooltip
                            {
                                ClilocId = clilocId,
                                Name = $"Tooltip_{clilocId}"
                            });
                        }
                        break;

                    default:
                        if (methodName is not null && _recursionDepth < MaxRecursionDepth)
                        {
                            var methodDecl = ResolveMethodOverload(methodName, args.Count);
                            if (methodDecl is not null)
                            {
                                InlineHelperMethod(methodDecl, args, doc, result);
                            }
                            else if (methodName.StartsWith("Add", StringComparison.Ordinal))
                            {
                                result.Warnings.Add(new ParseDiagnostic
                                {
                                    Line = line, Column = 1,
                                    Message = $"Unrecognized Add method: {methodName}",
                                    Severity = "Warning"
                                });
                            }
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                result.Warnings.Add(new ParseDiagnostic
                {
                    Line = line, Column = 1,
                    Message = $"Could not parse {methodName}: {ex.Message}",
                    Severity = "Warning"
                });
            }
            finally
            {
                _activeInvocation = prevInvocation;
                _activeMethodName = prevMethodName;
            }
        }
        else if (expression is AssignmentExpressionSyntax assignment)
        {
            ExecuteAssignment(assignment, doc);
        }
        else if (expression is PrefixUnaryExpressionSyntax prefixUnary)
        {
            ExecuteUnaryMutation(prefixUnary.Operand, prefixUnary.Kind());
        }
        else if (expression is PostfixUnaryExpressionSyntax postfixUnary)
        {
            ExecuteUnaryMutation(postfixUnary.Operand, postfixUnary.Kind());
        }
    }

    private MethodDeclarationSyntax? ResolveMethodOverload(string methodName, int argCount)
    {
        if (!_classMethods.TryGetValue(methodName, out var overloads) || overloads.Count == 0)
            return null;

        // Exact parameter count match first
        var exact = overloads.FirstOrDefault(m => m.ParameterList.Parameters.Count == argCount);
        if (exact is not null)
            return exact;

        // Match overload with default parameters
        var compatible = overloads.FirstOrDefault(m =>
        {
            int total = m.ParameterList.Parameters.Count;
            int required = m.ParameterList.Parameters.Count(p => p.Default is null);
            return argCount >= required && argCount <= total;
        });

        return compatible ?? overloads[0];
    }

    private void InlineHelperMethod(
        MethodDeclarationSyntax methodDecl,
        SeparatedSyntaxList<ArgumentSyntax> args,
        GumpDocument doc,
        ParseResult result)
    {
        var scopedContext = new Dictionary<string, string>(EvaluationContext, StringComparer.OrdinalIgnoreCase);
        var paramList = methodDecl.ParameterList.Parameters;

        for (int i = 0; i < paramList.Count; i++)
        {
            var pName = paramList[i].Identifier.Text;
            if (i < args.Count)
            {
                var argVal = ResolveExpressionValue(args[i].Expression);
                if (argVal is not null)
                    scopedContext[pName] = argVal;
            }
            else if (paramList[i].Default is not null)
            {
                var defVal = ResolveExpressionValue(paramList[i].Default!.Value);
                if (defVal is not null)
                    scopedContext[pName] = defVal;
            }
        }

        var previousContext = EvaluationContext;
        bool previousReturn = _shouldReturn;
        EvaluationContext = scopedContext;
        _shouldReturn = false;
        _recursionDepth++;

        try
        {
            if (methodDecl.Body is not null)
            {
                ParseStatements(methodDecl.Body.Statements, doc, result);
            }
        }
        finally
        {
            _recursionDepth--;
            _shouldReturn = previousReturn;
            EvaluationContext = previousContext;
        }
    }

    private void ExecuteAssignment(AssignmentExpressionSyntax assignment, GumpDocument? doc)
    {
        var propName = assignment.Left.ToString().Replace("this.", "").Trim();

        if (assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
        {
            var boolStr = ResolveValueAsString(assignment.Right)?.Trim().ToLowerInvariant();
            switch (propName)
            {
                case "Closable":
                    if (doc is not null) doc.IsClosable = boolStr == "true";
                    return;
                case "Disposable":
                    if (doc is not null) doc.IsDisposable = boolStr == "true";
                    return;
                case "Dragable":
                case "Draggable":
                case "Movable":
                case "Moveable":
                    if (doc is not null) doc.IsDraggable = boolStr == "true";
                    return;
                case "Resizable":
                case "Resizeable":
                    if (doc is not null) doc.IsResizable = boolStr == "true";
                    return;
            }

            var rightVal = ResolveExpressionValue(assignment.Right);
            if (rightVal is not null)
            {
                EvaluationContext[propName] = rightVal;
            }
            return;
        }

        // Compound assignment (+=, -=, *=, /=, %=, |=, &=, ^=)
        int currentInt = 0;
        if (EvaluationContext.TryGetValue(propName, out var existingStr))
            TryParseStringAsInt(existingStr, out currentInt);

        int? rhsInt = ResolveValueAsInt(assignment.Right);
        if (rhsInt.HasValue)
        {
            int updated = assignment.Kind() switch
            {
                SyntaxKind.AddAssignmentExpression => currentInt + rhsInt.Value,
                SyntaxKind.SubtractAssignmentExpression => currentInt - rhsInt.Value,
                SyntaxKind.MultiplyAssignmentExpression => currentInt * rhsInt.Value,
                SyntaxKind.DivideAssignmentExpression when rhsInt.Value != 0 => currentInt / rhsInt.Value,
                SyntaxKind.ModuloAssignmentExpression when rhsInt.Value != 0 => currentInt % rhsInt.Value,
                SyntaxKind.OrAssignmentExpression => currentInt | rhsInt.Value,
                SyntaxKind.AndAssignmentExpression => currentInt & rhsInt.Value,
                SyntaxKind.ExclusiveOrAssignmentExpression => currentInt ^ rhsInt.Value,
                SyntaxKind.LeftShiftAssignmentExpression => currentInt << rhsInt.Value,
                SyntaxKind.RightShiftAssignmentExpression => currentInt >> rhsInt.Value,
                _ => currentInt
            };
            EvaluationContext[propName] = updated.ToString(CultureInfo.InvariantCulture);
        }
        else if (assignment.IsKind(SyntaxKind.AddAssignmentExpression))
        {
            var rhsStr = ResolveValueAsString(assignment.Right) ?? string.Empty;
            EvaluationContext[propName] = (existingStr ?? string.Empty) + rhsStr;
        }
    }

    private void ExecuteUnaryMutation(ExpressionSyntax operand, SyntaxKind kind)
    {
        var varName = operand.ToString().Replace("this.", "").Trim();
        int current = 0;
        if (EvaluationContext.TryGetValue(varName, out var existingStr))
            TryParseStringAsInt(existingStr, out current);

        if (kind is SyntaxKind.PreIncrementExpression or SyntaxKind.PostIncrementExpression)
            EvaluationContext[varName] = (current + 1).ToString(CultureInfo.InvariantCulture);
        else if (kind is SyntaxKind.PreDecrementExpression or SyntaxKind.PostDecrementExpression)
            EvaluationContext[varName] = (current - 1).ToString(CultureInfo.InvariantCulture);
    }

    private string? ResolveExpressionValue(ExpressionSyntax? expr)
    {
        if (expr is null) return null;

        // If it's a pure string literal or interpolated string, resolve as string first
        if (expr is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression))
            return lit.Token.ValueText;
        if (expr is InterpolatedStringExpressionSyntax)
            return ResolveValueAsString(expr);

        // If it's a boolean comparison or logical expression (e.g., (m_PageType == page)), evaluate condition
        if (IsBooleanExpression(expr))
            return EvaluateCondition(expr) ? "true" : "false";

        // Try integer evaluation first so arithmetic (x + 20, 10 + (i * 18)) is stored as a concrete number!
        int? intVal = ResolveValueAsInt(expr);
        if (intVal.HasValue)
            return intVal.Value.ToString(CultureInfo.InvariantCulture);

        return ResolveValueAsString(expr);
    }

    private static bool IsBooleanExpression(ExpressionSyntax expr) => expr switch
    {
        ParenthesizedExpressionSyntax p => IsBooleanExpression(p.Expression),
        PrefixUnaryExpressionSyntax u when u.IsKind(SyntaxKind.LogicalNotExpression) => true,
        LiteralExpressionSyntax l when l.Kind() is SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression => true,
        BinaryExpressionSyntax b when b.Kind() is
            SyntaxKind.EqualsExpression or
            SyntaxKind.NotEqualsExpression or
            SyntaxKind.LessThanExpression or
            SyntaxKind.LessThanOrEqualExpression or
            SyntaxKind.GreaterThanExpression or
            SyntaxKind.GreaterThanOrEqualExpression or
            SyntaxKind.LogicalAndExpression or
            SyntaxKind.LogicalOrExpression => true,
        _ => false
    };

    private bool EvaluateCondition(ExpressionSyntax? condition)
    {
        if (condition is null) return true;

        if (condition is LiteralExpressionSyntax)
        {
            if (condition.IsKind(SyntaxKind.TrueLiteralExpression)) return true;
            if (condition.IsKind(SyntaxKind.FalseLiteralExpression)) return false;
        }

        if (condition is ParenthesizedExpressionSyntax parens)
        {
            return EvaluateCondition(parens.Expression);
        }

        if (condition is PrefixUnaryExpressionSyntax prefix && prefix.IsKind(SyntaxKind.LogicalNotExpression))
        {
            return !EvaluateCondition(prefix.Operand);
        }

        if (condition is BinaryExpressionSyntax binary)
        {
            if (binary.IsKind(SyntaxKind.LogicalAndExpression))
                return EvaluateCondition(binary.Left) && EvaluateCondition(binary.Right);

            if (binary.IsKind(SyntaxKind.LogicalOrExpression))
                return EvaluateCondition(binary.Left) || EvaluateCondition(binary.Right);

            var leftNum = ResolveValueAsInt(binary.Left);
            var rightNum = ResolveValueAsInt(binary.Right);

            if (leftNum.HasValue && rightNum.HasValue)
            {
                int l = leftNum.Value;
                int r = rightNum.Value;

                return binary.Kind() switch
                {
                    SyntaxKind.EqualsExpression => l == r,
                    SyntaxKind.NotEqualsExpression => l != r,
                    SyntaxKind.GreaterThanExpression => l > r,
                    SyntaxKind.LessThanExpression => l < r,
                    SyntaxKind.GreaterThanOrEqualExpression => l >= r,
                    SyntaxKind.LessThanOrEqualExpression => l <= r,
                    _ => false
                };
            }

            var leftStr = ResolveValueAsString(binary.Left);
            var rightStr = ResolveValueAsString(binary.Right);

            string ls = NormalizeNullOrMock(leftStr);
            string rs = NormalizeNullOrMock(rightStr);

            if (binary.IsKind(SyntaxKind.EqualsExpression))
                return SwitchLabelsMatch(ls, rs) || string.Equals(ls, rs, StringComparison.OrdinalIgnoreCase);
            if (binary.IsKind(SyntaxKind.NotEqualsExpression))
                return !(SwitchLabelsMatch(ls, rs) || string.Equals(ls, rs, StringComparison.OrdinalIgnoreCase));
        }

        if (condition is InvocationExpressionSyntax invocation)
        {
            var valStr = ResolveValueAsString(invocation);
            if (valStr is not null)
                return valStr.Equals("true", StringComparison.OrdinalIgnoreCase) || valStr == "1";
        }

        var identifier = condition.ToString().Replace("this.", "").Trim();
        if (EvaluationContext.TryGetValue(identifier, out string? boolVal))
        {
            return boolVal.Equals("true", StringComparison.OrdinalIgnoreCase) || boolVal == "1";
        }

        return false;
    }

    private static string NormalizeNullOrMock(string? val)
    {
        if (string.IsNullOrEmpty(val)) return string.Empty;
        if (val.Equals("null", StringComparison.OrdinalIgnoreCase) ||
            val.Equals("(mock)", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }
        return val;
    }

    private string? ResolveValueAsString(ExpressionSyntax? expr)
    {
        if (expr is null) return null;

        if (expr is ParenthesizedExpressionSyntax parens)
            return ResolveValueAsString(parens.Expression);

        if (expr is LiteralExpressionSyntax literal)
        {
            if (expr.IsKind(SyntaxKind.StringLiteralExpression))
                return literal.Token.ValueText;
            if (expr.IsKind(SyntaxKind.NullLiteralExpression))
                return "null";
            if (expr.IsKind(SyntaxKind.TrueLiteralExpression))
                return "true";
            if (expr.IsKind(SyntaxKind.FalseLiteralExpression))
                return "false";
            return literal.Token.ValueText;
        }

        if (expr is IdentifierNameSyntax id)
        {
            var varName = id.Identifier.Text;
            if (EvaluationContext.TryGetValue(varName, out string? val))
                return val;
            return varName;
        }

        if (expr is ConditionalExpressionSyntax condExpr)
        {
            bool cond = EvaluateCondition(condExpr.Condition);
            return cond ? ResolveValueAsString(condExpr.WhenTrue) : ResolveValueAsString(condExpr.WhenFalse);
        }

        if (expr is BinaryExpressionSyntax binary)
        {
            var intVal = ResolveValueAsInt(binary);
            if (intVal.HasValue)
                return intVal.Value.ToString(CultureInfo.InvariantCulture);

            if (binary.IsKind(SyntaxKind.AddExpression))
            {
                string left = ResolveValueAsString(binary.Left) ?? string.Empty;
                string right = ResolveValueAsString(binary.Right) ?? string.Empty;
                return left + right;
            }
        }

        if (expr is InterpolatedStringExpressionSyntax interpolated)
        {
            var sb = new StringBuilder();
            foreach (var content in interpolated.Contents)
            {
                if (content is InterpolatedStringTextSyntax textSyntax)
                {
                    sb.Append(textSyntax.TextToken.ValueText);
                }
                else if (content is InterpolationSyntax interpolation)
                {
                    var val = ResolveExpressionValue(interpolation.Expression);
                    sb.Append(val ?? string.Empty);
                }
            }
            return sb.ToString();
        }

        if (expr is ElementAccessExpressionSyntax elemAccess)
        {
            string targetName = elemAccess.Expression.ToString().Replace("this.", "").Trim();
            if (elemAccess.ArgumentList.Arguments.Count > 0)
            {
                int? idx = ResolveValueAsInt(elemAccess.ArgumentList.Arguments[0].Expression);
                if (idx.HasValue && EvaluationContext.TryGetValue($"{targetName}[{idx.Value}]", out var arrElem))
                {
                    return arrElem;
                }
            }
        }

        if (expr is MemberAccessExpressionSyntax memberAccess)
        {
            var objName = memberAccess.Expression.ToString().Replace("this.", "").Trim();
            var propName = memberAccess.Name.Identifier.Text;

            if (EvaluationContext.TryGetValue($"{objName}.{propName}", out string? dottedVal))
                return dottedVal;

            if (propName.Equals("Name", StringComparison.OrdinalIgnoreCase))
            {
                if (EvaluationContext.TryGetValue("Name", out string? nameVal)) return nameVal;
                if (EvaluationContext.TryGetValue(objName + "Name", out string? objNameVal)) return objNameVal;
            }

            if (EvaluationContext.TryGetValue(propName, out string? propVal))
                return propVal;

            return $"{objName}.{propName}";
        }

        if (expr is InvocationExpressionSyntax invocation)
        {
            var mName = GetMethodName(invocation);
            var args = invocation.ArgumentList.Arguments;

            if (mName is not null && _recursionDepth < MaxRecursionDepth)
            {
                var method = ResolveMethodOverload(mName, args.Count);
                if (method is not null)
                {
                    return EvaluateMethodReturnString(method, args);
                }
            }

            if (mName == "ToString")
            {
                if (invocation.Expression is MemberAccessExpressionSyntax ma)
                    return ResolveExpressionValue(ma.Expression);
            }
            else if (mName == "Format" && invocation.Expression.ToString().Contains("String", StringComparison.OrdinalIgnoreCase))
            {
                if (args.Count > 0)
                {
                    var formatStr = ResolveValueAsString(args[0].Expression) ?? string.Empty;
                    var formatArgs = new object[args.Count - 1];
                    for (int i = 1; i < args.Count; i++)
                    {
                        var intArg = ResolveValueAsInt(args[i].Expression);
                        if (intArg.HasValue)
                            formatArgs[i - 1] = intArg.Value;
                        else
                            formatArgs[i - 1] = ResolveValueAsString(args[i].Expression) ?? string.Empty;
                    }
                    try
                    {
                        return string.Format(CultureInfo.InvariantCulture, formatStr, formatArgs);
                    }
                    catch
                    {
                        return formatStr;
                    }
                }
            }
        }

        var rawText = expr.ToString().Replace("this.", "").Trim();
        if (EvaluationContext.TryGetValue(rawText, out string? value))
            return value;

        return rawText.Trim('"', '@', ' ');
    }

    private string? EvaluateMethodReturnString(MethodDeclarationSyntax method, SeparatedSyntaxList<ArgumentSyntax> args)
    {
        var scopedContext = new Dictionary<string, string>(EvaluationContext, StringComparer.OrdinalIgnoreCase);
        var paramList = method.ParameterList.Parameters;
        for (int i = 0; i < paramList.Count; i++)
        {
            if (i < args.Count)
            {
                var val = ResolveExpressionValue(args[i].Expression);
                if (val is not null)
                    scopedContext[paramList[i].Identifier.Text] = val;
            }
            else if (paramList[i].Default is not null)
            {
                var defVal = ResolveExpressionValue(paramList[i].Default!.Value);
                if (defVal is not null)
                    scopedContext[paramList[i].Identifier.Text] = defVal;
            }
        }

        var previousContext = EvaluationContext;
        EvaluationContext = scopedContext;
        _recursionDepth++;

        try
        {
            if (method.ExpressionBody is not null)
            {
                return ResolveExpressionValue(method.ExpressionBody.Expression);
            }

            if (method.Body is not null)
            {
                foreach (var stmt in method.Body.Statements)
                {
                    if (stmt is ReturnStatementSyntax retStmt && retStmt.Expression is not null)
                        return ResolveExpressionValue(retStmt.Expression);
                    if (stmt is LocalDeclarationStatementSyntax localDecl)
                        ExecuteLocalDeclaration(localDecl.Declaration);
                    else if (stmt is IfStatementSyntax ifStmt)
                    {
                        if (EvaluateCondition(ifStmt.Condition))
                        {
                            var ret = ifStmt.Statement.DescendantNodesAndSelf().OfType<ReturnStatementSyntax>().FirstOrDefault();
                            if (ret?.Expression is not null)
                                return ResolveExpressionValue(ret.Expression);
                        }
                        else if (ifStmt.Else is not null)
                        {
                            var ret = ifStmt.Else.Statement.DescendantNodesAndSelf().OfType<ReturnStatementSyntax>().FirstOrDefault();
                            if (ret?.Expression is not null)
                                return ResolveExpressionValue(ret.Expression);
                        }
                    }
                }
            }
            return null;
        }
        finally
        {
            _recursionDepth--;
            EvaluationContext = previousContext;
        }
    }

    private int? ResolveValueAsInt(ExpressionSyntax? expr)
    {
        if (expr is null) return null;

        if (expr is ParenthesizedExpressionSyntax parens)
            return ResolveValueAsInt(parens.Expression);

        if (expr is CastExpressionSyntax cast)
            return ResolveValueAsInt(cast.Expression);

        if (expr is PrefixUnaryExpressionSyntax prefix)
        {
            var inner = ResolveValueAsInt(prefix.Operand);
            if (inner.HasValue)
            {
                if (prefix.IsKind(SyntaxKind.UnaryMinusExpression)) return -inner.Value;
                if (prefix.IsKind(SyntaxKind.UnaryPlusExpression)) return inner.Value;
                if (prefix.IsKind(SyntaxKind.BitwiseNotExpression)) return ~inner.Value;
            }
            return null;
        }

        if (expr is ConditionalExpressionSyntax condExpr)
        {
            return EvaluateCondition(condExpr.Condition)
                ? ResolveValueAsInt(condExpr.WhenTrue)
                : ResolveValueAsInt(condExpr.WhenFalse);
        }

        if (expr is BinaryExpressionSyntax binary)
        {
            var left = ResolveValueAsInt(binary.Left);
            var right = ResolveValueAsInt(binary.Right);
            if (left.HasValue && right.HasValue)
            {
                int l = left.Value;
                int r = right.Value;
                return binary.Kind() switch
                {
                    SyntaxKind.AddExpression => l + r,
                    SyntaxKind.SubtractExpression => l - r,
                    SyntaxKind.MultiplyExpression => l * r,
                    SyntaxKind.DivideExpression when r != 0 => l / r,
                    SyntaxKind.ModuloExpression when r != 0 => l % r,
                    SyntaxKind.LeftShiftExpression => l << r,
                    SyntaxKind.RightShiftExpression => l >> r,
                    SyntaxKind.BitwiseAndExpression => l & r,
                    SyntaxKind.BitwiseOrExpression => l | r,
                    SyntaxKind.ExclusiveOrExpression => l ^ r,
                    _ => null
                };
            }
            return null;
        }

        if (expr is LiteralExpressionSyntax literal)
        {
            if (expr.IsKind(SyntaxKind.NumericLiteralExpression))
            {
                var text = literal.Token.Text.TrimEnd('u', 'U', 'l', 'L');
                if (TryParseStringAsInt(text, out int litVal))
                    return litVal;
            }
            return null;
        }

        if (expr is ElementAccessExpressionSyntax elemAccess)
        {
            string targetName = elemAccess.Expression.ToString().Replace("this.", "").Trim();
            if (elemAccess.ArgumentList.Arguments.Count > 0)
            {
                int? idx = ResolveValueAsInt(elemAccess.ArgumentList.Arguments[0].Expression);
                if (idx.HasValue &&
                    EvaluationContext.TryGetValue($"{targetName}[{idx.Value}]", out var arrElem) &&
                    TryParseStringAsInt(arrElem, out int elemInt))
                {
                    return elemInt;
                }
            }
            return null;
        }

        if (expr is InvocationExpressionSyntax invocation)
        {
            var mName = GetMethodName(invocation);
            var args = invocation.ArgumentList.Arguments;
            if (mName == "Max" && args.Count >= 2)
            {
                var a = ResolveValueAsInt(args[0].Expression);
                var b = ResolveValueAsInt(args[1].Expression);
                if (a.HasValue && b.HasValue) return Math.Max(a.Value, b.Value);
            }
            else if (mName == "Min" && args.Count >= 2)
            {
                var a = ResolveValueAsInt(args[0].Expression);
                var b = ResolveValueAsInt(args[1].Expression);
                if (a.HasValue && b.HasValue) return Math.Min(a.Value, b.Value);
            }
            else if (mName == "Abs" && args.Count >= 1)
            {
                var a = ResolveValueAsInt(args[0].Expression);
                if (a.HasValue) return Math.Abs(a.Value);
            }
            else if (mName is not null && _recursionDepth < MaxRecursionDepth)
            {
                var method = ResolveMethodOverload(mName, args.Count);
                if (method is not null)
                {
                    var retStr = EvaluateMethodReturnString(method, args);
                    if (TryParseStringAsInt(retStr, out int retInt))
                        return retInt;
                }
            }
            return null;
        }

        if (expr is IdentifierNameSyntax id)
        {
            if (EvaluationContext.TryGetValue(id.Identifier.Text, out var strVal))
            {
                if (TryParseStringAsInt(strVal, out int parsed))
                    return parsed;
                // Secondary lookup if strVal is an enum identifier
                if (EvaluationContext.TryGetValue(strVal, out var enumVal) && TryParseStringAsInt(enumVal, out int enumInt))
                    return enumInt;
            }
            return null;
        }

        if (expr is MemberAccessExpressionSyntax memberAccess)
        {
            string objName = memberAccess.Expression.ToString().Replace("this.", "").Trim();
            string propName = memberAccess.Name.Identifier.Text;

            if (EvaluationContext.TryGetValue($"{objName}.{propName}", out var dottedVal) &&
                TryParseStringAsInt(dottedVal, out int dInt))
            {
                return dInt;
            }

            if (EvaluationContext.TryGetValue(propName, out var propVal) &&
                TryParseStringAsInt(propVal, out int pInt))
            {
                return pInt;
            }

            if (propName is "Count" or "Length")
            {
                if (EvaluationContext.TryGetValue(objName, out var objVal) &&
                    (objVal.Equals("null", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(objVal)))
                {
                    return 0;
                }
                return 0;
            }

            return null;
        }

        var fallbackStr = expr.ToString().Replace("this.", "").Trim();
        if (EvaluationContext.TryGetValue(fallbackStr, out var ctxVal) && TryParseStringAsInt(ctxVal, out int fbInt))
            return fbInt;

        if (TryParseStringAsInt(fallbackStr, out int rawInt))
            return rawInt;

        return null;
    }

    private static bool TryParseStringAsInt(string? str, out int result)
    {
        result = 0;
        if (string.IsNullOrWhiteSpace(str))
            return false;

        string clean = str.Trim().TrimEnd('u', 'U', 'l', 'L');
        if (clean.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return int.TryParse(clean[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out result);
        }

        return int.TryParse(clean, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
    }

    private bool? ResolveValueAsBool(ExpressionSyntax expr)
    {
        var resolvedStr = ResolveValueAsString(expr)?.ToLowerInvariant().Trim();
        if (resolvedStr == "true" || resolvedStr == "1") return true;
        if (resolvedStr == "false" || resolvedStr == "0") return false;

        return EvaluateCondition(expr);
    }

    private static void AutoFitCanvas(GumpDocument doc)
    {
        int maxRight = 400;
        int maxBottom = 300;

        foreach (var page in doc.Pages)
        {
            foreach (var el in page.Elements)
            {
                int right = el.X + Math.Max(el.Width, 20);
                int bottom = el.Y + Math.Max(el.Height, 20);
                if (right > maxRight) maxRight = right;
                if (bottom > maxBottom) maxBottom = bottom;
            }
        }

        doc.CanvasWidth = Math.Max(400, ((maxRight + 60) / 50) * 50);
        doc.CanvasHeight = Math.Max(300, ((maxBottom + 60) / 50) * 50);
    }

    private void AddToPage(GumpDocument doc, int pageNumber, GumpElement element)
    {
        element.Page = pageNumber;
        if (_activeInvocation is not null && !string.IsNullOrEmpty(_activeMethodName))
        {
            AttachSourceProvenance(element, _activeInvocation, _activeMethodName);
        }
        var page = doc.GetOrCreatePage(pageNumber);
        page.Elements.Add(element);
    }

    private void AttachSourceProvenance(GumpElement element, InvocationExpressionSyntax invocation, string methodName)
    {
        var args = invocation.ArgumentList.Arguments;
        var span = invocation.Span;
        int line = invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

        bool hasDynamicArt = methodName switch
        {
            "AddBackground" or "AddResizeGump" or "AddImageTiled" => IsArgDynamic(args, 4),
            "AddImage" or "AddGumpPicture" or "AddSpriteImage" => IsArgDynamic(args, 2),
            "AddButton" or "AddImageTiledButton" or "AddCheck" or "AddRadio" => IsArgDynamic(args, 2) || IsArgDynamic(args, 3),
            "AddItem" => IsArgDynamic(args, 2),
            _ => false
        };

        bool hasDynamicCoords = IsArgDynamic(args, 0) || IsArgDynamic(args, 1) ||
            (methodName is "AddBackground" or "AddResizeGump" or "AddImageTiled" or "AddAlphaRegion" or "AddHtml" or "AddHtmlLocalized" or "AddLabelCropped" or "AddTextEntry" or "AddTextEntryLimited"
                && (IsArgDynamic(args, 2) || IsArgDynamic(args, 3)));

        bool hasDynamicHue = methodName switch
        {
            "AddLabel" => IsArgDynamic(args, 2),
            "AddLabelCropped" or "AddTextEntry" or "AddTextEntryLimited" => IsArgDynamic(args, 4),
            "AddImage" or "AddGumpPicture" or "AddItem" => args.Count >= 4 && IsArgDynamic(args, 3),
            _ => false
        };

        bool hasDynamicText = methodName switch
        {
            "AddLabel" => IsArgDynamicString(args, 3),
            "AddHtml" => IsArgDynamicString(args, 4),
            "AddLabelCropped" => IsArgDynamicString(args, 5),
            _ => false
        };

        // Check leading/trailing comments on the statement for GumpForge provenance markers
        string? markerTemplateId = null;
        string? markerComponentId = null;
        var stmt = invocation.FirstAncestorOrSelf<StatementSyntax>();
        if (stmt is not null)
        {
            string triviaText = stmt.GetLeadingTrivia().ToFullString() + " " + stmt.GetTrailingTrivia().ToFullString();
            var match = System.Text.RegularExpressions.Regex.Match(
                triviaText,
                @"\[GumpForge:Template=([^,\]]+)(?:,Part=([^\]]+))?\]",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (match.Success)
            {
                markerTemplateId = match.Groups[1].Value.Trim();
                markerComponentId = match.Groups[2].Success ? match.Groups[2].Value.Trim() : null;
                element.TemplateInfo = new ElementTemplateProvenance
                {
                    TemplateId = markerTemplateId,
                    ComponentId = markerComponentId
                };
            }
        }

        element.SourceInfo = new ElementSourceProvenance
        {
            SourceFilePath = SourceFilePath ?? string.Empty,
            LineNumber = line,
            SpanStart = span.Start,
            SpanLength = span.Length,
            MethodName = methodName,
            CallSiteId = $"{SourceFilePath ?? "<mem>"}:{span.Start}:{span.Length}",
            IsLoopGenerated = _loopDepth > 0,
            IsHelperCall = _recursionDepth > 0,
            HasDynamicArtId = hasDynamicArt,
            HasDynamicCoords = hasDynamicCoords,
            HasDynamicHue = hasDynamicHue,
            HasDynamicText = hasDynamicText,
            MarkerTemplateId = markerTemplateId,
            MarkerComponentId = markerComponentId,
            RawArguments = args.Select(a => a.Expression.ToString()).ToList()
        };
    }

    private bool IsArgDynamic(SeparatedSyntaxList<ArgumentSyntax> args, int index)
    {
        if (index >= args.Count) return false;
        return !IsSimpleLiteralOrConstExpression(args[index].Expression);
    }

    private static bool IsArgDynamicString(SeparatedSyntaxList<ArgumentSyntax> args, int index)
    {
        if (index >= args.Count) return false;
        return args[index].Expression is not LiteralExpressionSyntax;
    }

    private bool IsSimpleLiteralOrConstExpression(ExpressionSyntax expr)
    {
        switch (expr)
        {
            case LiteralExpressionSyntax:
                return true;
            case PrefixUnaryExpressionSyntax unary when unary.Operand is LiteralExpressionSyntax:
                return true;
            case ParenthesizedExpressionSyntax paren:
                return IsSimpleLiteralOrConstExpression(paren.Expression);
            case IdentifierNameSyntax id:
                return _simpleConstNames.Contains(id.Identifier.Text);
            default:
                return false;
        }
    }

    private static string? GetMethodName(InvocationExpressionSyntax invocation)
    {
        return invocation.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name.Identifier.Text,
            IdentifierNameSyntax id => id.Identifier.Text,
            _ => null
        };
    }

    private int Arg(SeparatedSyntaxList<ArgumentSyntax> args, int index)
    {
        if (index >= args.Count) return 0;
        return ResolveValueAsInt(args[index].Expression) ?? 0;
    }

    private bool ArgBool(SeparatedSyntaxList<ArgumentSyntax> args, int index)
    {
        if (index >= args.Count) return false;
        return ResolveValueAsBool(args[index].Expression) ?? false;
    }

    private string ArgString(SeparatedSyntaxList<ArgumentSyntax> args, int index)
    {
        if (index >= args.Count) return string.Empty;
        return ResolveValueAsString(args[index].Expression) ?? string.Empty;
    }

    private static GumpButtonType ParseButtonType(SeparatedSyntaxList<ArgumentSyntax> args, int index)
    {
        if (index >= args.Count) return GumpButtonType.Reply;
        var text = args[index].Expression.ToString();
        if (text.Contains("Page", StringComparison.OrdinalIgnoreCase)) return GumpButtonType.Page;
        if (text.Contains("Reply", StringComparison.OrdinalIgnoreCase)) return GumpButtonType.Reply;
        if (int.TryParse(text, out int val))
            return val == 0 ? GumpButtonType.Page : GumpButtonType.Reply;
        return GumpButtonType.Reply;
    }

    private static readonly string[] MagerySpellNames =
    [
        // Circle 1
        "Clumsy", "Create Food", "Feeblemind", "Heal", "Magic Arrow", "Night Sight", "Reactive Armor", "Weaken",
        // Circle 2
        "Agility", "Cunning", "Cure", "Harm", "Magic Trap", "Magic Untrap", "Protection", "Strength",
        // Circle 3
        "Bless", "Fireball", "Magic Lock", "Poison", "Telekinesis", "Teleport", "Unlock", "Wall of Stone",
        // Circle 4
        "Arch Cure", "Arch Protection", "Curse", "Fire Field", "Greater Heal", "Lightning", "Mana Drain", "Recall",
        // Circle 5
        "Blade Spirits", "Dispel Field", "Incognito", "Magic Reflection", "Mind Blast", "Paralyze", "Poison Field", "Summ. Creature",
        // Circle 6
        "Dispel", "Energy Bolt", "Explosion", "Invisibility", "Mark", "Mass Curse", "Paralyze Field", "Reveal",
        // Circle 7
        "Chain Lightning", "Energy Field", "Flamestrike", "Gate Travel", "Mana Vampire", "Mass Dispel", "Meteor Swarm", "Polymorph",
        // Circle 8
        "Earthquake", "Energy Vortex", "Resurrection", "Summon Air Elem.", "Summon Daemon", "Summon Earth Elem.", "Summon Fire Elem.", "Summon Water Elem."
    ];

    private void TrySynthesizeClientGump(ClassDeclarationSyntax classDecl, GumpDocument doc)
    {
        string className = classDecl.Identifier.Text;
        string baseTypes = classDecl.BaseList is not null
            ? string.Join(" ", classDecl.BaseList.Types.Select(t => t.Type.ToString()))
            : string.Empty;

        if (className.Contains("Spellbook", StringComparison.OrdinalIgnoreCase) ||
            baseTypes.Contains("Spellbook", StringComparison.OrdinalIgnoreCase))
        {
            doc.IsClientSynthesized = true;
            ulong content = ulong.MaxValue;
            if (EvaluationContext.TryGetValue("Content", out var contentStr) && !string.IsNullOrWhiteSpace(contentStr))
            {
                string clean = contentStr.Trim();
                if (clean.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                {
                    ulong.TryParse(clean[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out content);
                }
                else
                {
                    ulong.TryParse(clean, NumberStyles.Integer, CultureInfo.InvariantCulture, out content);
                }
            }

            int bookGumpId = 2220; // 0x8AC standard Magery spellbook
            if (className.Contains("Necro", StringComparison.OrdinalIgnoreCase)) bookGumpId = 0x2B00;
            else if (className.Contains("Chival", StringComparison.OrdinalIgnoreCase) || className.Contains("Paladin", StringComparison.OrdinalIgnoreCase)) bookGumpId = 0x2B01;
            else if (className.Contains("Bushido", StringComparison.OrdinalIgnoreCase)) bookGumpId = 0x2B02;
            else if (className.Contains("Ninjitsu", StringComparison.OrdinalIgnoreCase)) bookGumpId = 0x2B03;
            else if (className.Contains("Arcan", StringComparison.OrdinalIgnoreCase) || className.Contains("Weav", StringComparison.OrdinalIgnoreCase)) bookGumpId = 0x2B04;
            else if (className.Contains("Mystic", StringComparison.OrdinalIgnoreCase) || className.Contains("Element", StringComparison.OrdinalIgnoreCase)) bookGumpId = 0x2B2F;

            // Page 0: Book cover & circle tabs
            _currentPage = 0;
            AddToPage(doc, _currentPage, new GumpImage { X = 0, Y = 0, Width = 400, Height = 250, GumpId = bookGumpId, Name = "Spellbook_Cover" });
            if (bookGumpId == 2220)
            {
                AddToPage(doc, _currentPage, new GumpButton { X = 58, Y = 196, Width = 32, Height = 20, NormalId = 2225, PressedId = 2225, ButtonType = GumpButtonType.Page, Param = 1, Name = "Tab_Circles_1_2" });
                AddToPage(doc, _currentPage, new GumpButton { X = 93, Y = 196, Width = 32, Height = 20, NormalId = 2226, PressedId = 2226, ButtonType = GumpButtonType.Page, Param = 2, Name = "Tab_Circles_3_4" });
                AddToPage(doc, _currentPage, new GumpButton { X = 130, Y = 196, Width = 32, Height = 20, NormalId = 2227, PressedId = 2227, ButtonType = GumpButtonType.Page, Param = 3, Name = "Tab_Circles_5_6" });
                AddToPage(doc, _currentPage, new GumpButton { X = 164, Y = 196, Width = 32, Height = 20, NormalId = 2228, PressedId = 2228, ButtonType = GumpButtonType.Page, Param = 4, Name = "Tab_Circles_7_8" });
            }

            // Pages 1..4: 2 Circles per spread
            for (int spread = 1; spread <= 4; spread++)
            {
                _currentPage = spread;

                if (spread > 1)
                {
                    AddToPage(doc, _currentPage, new GumpButton { X = 50, Y = 8, Width = 20, Height = 20, NormalId = 2235, PressedId = 2235, ButtonType = GumpButtonType.Page, Param = spread - 1, Name = $"PrevPage_{spread - 1}" });
                }
                if (spread < 4)
                {
                    AddToPage(doc, _currentPage, new GumpButton { X = 321, Y = 8, Width = 20, Height = 20, NormalId = 2236, PressedId = 2236, ButtonType = GumpButtonType.Page, Param = spread + 1, Name = $"NextPage_{spread + 1}" });
                }

                int leftCircle = (spread - 1) * 2 + 1;
                int rightCircle = leftCircle + 1;

                AddToPage(doc, _currentPage, new GumpLabel { X = 85, Y = 10, Text = $"Circle {leftCircle}", Hue = 0x388, Name = $"Header_Circle_{leftCircle}" });
                AddToPage(doc, _currentPage, new GumpLabel { X = 245, Y = 10, Text = $"Circle {rightCircle}", Hue = 0x388, Name = $"Header_Circle_{rightCircle}" });

                int leftSlot = 0;
                for (int s = 0; s < 8; s++)
                {
                    int spellIdx = (leftCircle - 1) * 8 + s;
                    if (((content >> spellIdx) & 1UL) != 0)
                    {
                        int y = 34 + leftSlot * 16;
                        AddToPage(doc, _currentPage, new GumpButton { X = 62, Y = y + 3, Width = 12, Height = 12, NormalId = 2103, PressedId = 2104, ButtonType = GumpButtonType.Reply, ButtonId = 100 + spellIdx, Name = $"Cast_{MagerySpellNames[spellIdx]}" });
                        AddToPage(doc, _currentPage, new GumpLabel { X = 78, Y = y, Text = MagerySpellNames[spellIdx], Hue = 0, Name = $"Spell_{MagerySpellNames[spellIdx]}" });
                        leftSlot++;
                    }
                }

                int rightSlot = 0;
                for (int s = 0; s < 8; s++)
                {
                    int spellIdx = (rightCircle - 1) * 8 + s;
                    if (((content >> spellIdx) & 1UL) != 0)
                    {
                        int y = 34 + rightSlot * 16;
                        AddToPage(doc, _currentPage, new GumpButton { X = 225, Y = y + 3, Width = 12, Height = 12, NormalId = 2103, PressedId = 2104, ButtonType = GumpButtonType.Reply, ButtonId = 100 + spellIdx, Name = $"Cast_{MagerySpellNames[spellIdx]}" });
                        AddToPage(doc, _currentPage, new GumpLabel { X = 241, Y = y, Text = MagerySpellNames[spellIdx], Hue = 0, Name = $"Spell_{MagerySpellNames[spellIdx]}" });
                        rightSlot++;
                    }
                }
            }
        }
        else if (className.Contains("Container", StringComparison.OrdinalIgnoreCase) ||
                 baseTypes.Contains("Container", StringComparison.OrdinalIgnoreCase))
        {
            doc.IsClientSynthesized = true;
            int gumpId = 60; // 0x3C Backpack default
            if (EvaluationContext.TryGetValue("GumpID", out var gidStr) && int.TryParse(gidStr, out int parsedGid) && parsedGid > 0)
            {
                gumpId = parsedGid;
            }
            else if (className.Contains("Bag", StringComparison.OrdinalIgnoreCase)) gumpId = 61;
            else if (className.Contains("Pouch", StringComparison.OrdinalIgnoreCase)) gumpId = 64;
            else if (className.Contains("MetalChest", StringComparison.OrdinalIgnoreCase)) gumpId = 66;
            else if (className.Contains("WoodenChest", StringComparison.OrdinalIgnoreCase)) gumpId = 73;
            else if (className.Contains("Crate", StringComparison.OrdinalIgnoreCase)) gumpId = 74;

            _currentPage = 0;
            AddToPage(doc, _currentPage, new GumpImage { X = 0, Y = 0, Width = 250, Height = 220, GumpId = gumpId, Name = $"Container_0x{gumpId:X}" });
            AddToPage(doc, _currentPage, new GumpItem { X = 54, Y = 72, Width = 44, Height = 44, ItemId = 0x0EED, Hue = 0, Name = "Gold_Pile" });
            AddToPage(doc, _currentPage, new GumpItem { X = 96, Y = 84, Width = 44, Height = 44, ItemId = 0x0EFA, Hue = 0, Name = "Spellbook_Item" });
            AddToPage(doc, _currentPage, new GumpItem { X = 138, Y = 76, Width = 44, Height = 44, ItemId = 0x0F0C, Hue = 0, Name = "Heal_Potion" });
        }
        else if (className.Contains("Book", StringComparison.OrdinalIgnoreCase) ||
                 baseTypes.Contains("Book", StringComparison.OrdinalIgnoreCase))
        {
            doc.IsClientSynthesized = true;
            string title = EvaluationContext.GetValueOrDefault("Title", className);
            string author = EvaluationContext.GetValueOrDefault("Author", "Scribe");

            _currentPage = 0;
            AddToPage(doc, _currentPage, new GumpImage { X = 0, Y = 0, Width = 400, Height = 250, GumpId = 500, Name = "Book_Background" });
            AddToPage(doc, _currentPage, new GumpLabel { X = 60, Y = 35, Text = title, Hue = 0, Name = "Book_Title" });
            AddToPage(doc, _currentPage, new GumpLabel { X = 60, Y = 110, Text = "by", Hue = 0, Name = "Book_By" });
            AddToPage(doc, _currentPage, new GumpLabel { X = 60, Y = 135, Text = author, Hue = 0, Name = "Book_Author" });
        }
    }
}
