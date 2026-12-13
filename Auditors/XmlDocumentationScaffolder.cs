using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Frozen;
using System.Security;

namespace BlackStarHydra360.Auditors;

/// <summary><!-- scaffold -->Scaffold documentation for class XmlDocumentationScaffolder.</summary>
public static class XmlDocumentationScaffolder
{
    private static readonly CSharpParseOptions DefaultParseOptions = new(LanguageVersion.Preview);

    private static readonly FrozenSet<string> SupportedRules = new[]
    {
        "SA1600", "SA1601", "SA1602", "SA1606", "SA1614", "SA1622"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary><!-- scaffold -->Scaffold documentation for method TryScaffoldAtLine.</summary>
    /// <param name="source"><!-- scaffold -->Scaffold documentation for string parameter source.</param>
    /// <param name="lineNumber"><!-- scaffold -->Scaffold documentation for int parameter lineNumber.</param>
    /// <param name="ruleId"><!-- scaffold -->Scaffold documentation for string parameter ruleId.</param>
    /// <param name="updatedSource"><!-- scaffold -->Scaffold documentation for string parameter updatedSource.</param>
    /// <param name="summary"><!-- scaffold -->Scaffold documentation for string parameter summary.</param>
    /// <param name="detail"><!-- scaffold -->Scaffold documentation for string parameter detail.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the bool result.</returns>
    public static bool TryScaffoldAtLine(
        string source,
        int lineNumber,
        string ruleId,
        out string updatedSource,
        out string summary,
        out string detail)
    {
        updatedSource = source;
        summary = string.Empty;
        detail = string.Empty;

        if (string.IsNullOrWhiteSpace(source) || lineNumber < 1 || !SupportedRules.Contains(ruleId))
            return false;

        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, DefaultParseOptions);
        int baselineSyntaxErrors = tree.GetDiagnostics().Count(static d => d.Severity == DiagnosticSeverity.Error);
        SyntaxNode root = tree.GetRoot();

        SyntaxNode? target = root.DescendantNodesAndSelf()
            .Where(IsDocumentationTarget)
            .Where(node =>
            {
                FileLinePositionSpan span = node.GetLocation().GetMappedLineSpan();
                return lineNumber >= span.StartLinePosition.Line + 1 &&
                       lineNumber <= span.EndLinePosition.Line + 1;
            })
            .OrderBy(static node => node.Span.Length)
            .FirstOrDefault();

        if (target is null)
            return false;

        if (ruleId.Equals("SA1602", StringComparison.OrdinalIgnoreCase) &&
            target is not EnumMemberDeclarationSyntax)
        {
            return false;
        }

        string name = GetName(target);
        string kind = GetKind(target);

        if (TryFillEmptySummary(root, target, kind, name, out SyntaxNode filledRoot))
        {
            string filledCandidate = filledRoot.ToFullString();
            if (filledCandidate != source &&
                IsSyntaxValid(filledCandidate, baselineSyntaxErrors))
            {
                updatedSource = filledCandidate;
                summary = $"Populated empty XML summary scaffold for {kind} '{name}'";
                detail = "Filled empty <summary> element with marked scaffold; authorship is still required.";
                return true;
            }
        }

        string leadingText = target.GetLeadingTrivia().ToFullString();
        List<string> generatedLines = [];

        if (target is EnumMemberDeclarationSyntax enumMember)
        {
            if (!HasSummaryTag(leadingText))
            {
                generatedLines.Add($"/// <summary><!-- scaffold -->Scaffold documentation for enum value {Escape(enumMember.Identifier.ValueText)}.</summary>");
            }
        }
        else
        {
            if (!HasSummaryTag(leadingText))
            {
                generatedLines.Add($"/// <summary><!-- scaffold -->Scaffold documentation for {Escape(kind)} {Escape(name)}.</summary>");
            }

            AddParameterDocumentation(target, leadingText, generatedLines);
            AddTypeParameterDocumentation(target, leadingText, generatedLines);
            AddReturnDocumentation(target, leadingText, generatedLines);
        }

        if (generatedLines.Count == 0)
            return false;

        int lineStart = target.SpanStart == 0
            ? 0
            : source.LastIndexOf('\n', target.SpanStart - 1) + 1;
        ReadOnlySpan<char> prefix = source.AsSpan(lineStart, target.SpanStart - lineStart);
        string newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        string candidate;
        if (prefix.IsWhiteSpace())
        {
            string indent = prefix.ToString();
            string scaffold = string.Join(newline, generatedLines.Select(line => indent + line)) + newline;
            candidate = source.Insert(lineStart, scaffold);
        }
        else
        {
            int containerStart = target.Parent?.SpanStart ?? lineStart;
            int containerLineStart = containerStart == 0
                ? 0
                : source.LastIndexOf('\n', containerStart - 1) + 1;
            ReadOnlySpan<char> containerPrefix = source.AsSpan(containerLineStart, containerStart - containerLineStart);
            int indentLength = containerPrefix.IndexOfAnyExcept(' ', '\t');
            string baseIndent = indentLength < 0
                ? containerPrefix.ToString()
                : containerPrefix[..indentLength].ToString();
            string memberIndent = baseIndent + "    ";
            string scaffold = newline + string.Join(newline, generatedLines.Select(line => memberIndent + line)) + newline + memberIndent;
            candidate = source.Insert(target.SpanStart, scaffold);
        }

        if (!IsSyntaxValid(candidate, baselineSyntaxErrors))
            return false;

        updatedSource = candidate;
        summary = $"Generated XML documentation scaffold for {kind} '{name}'";
        detail = $"Added {generatedLines.Count} marked scaffold element(s); authorship is still required.";
        return true;
    }

    private static bool IsSyntaxValid(string candidateSource, int baselineSyntaxErrors)
    {
        SyntaxTree verifyTree = CSharpSyntaxTree.ParseText(candidateSource, DefaultParseOptions);
        int candidateErrors = verifyTree.GetDiagnostics().Count(static d => d.Severity == DiagnosticSeverity.Error);
        return candidateErrors <= baselineSyntaxErrors;
    }

    private static bool HasSummaryTag(string leadingText) =>
        leadingText.Contains("<summary>", StringComparison.Ordinal) ||
        leadingText.Contains("<summary/>", StringComparison.Ordinal) ||
        leadingText.Contains("<summary />", StringComparison.Ordinal);

    private static bool TryFillEmptySummary(
        SyntaxNode root,
        SyntaxNode target,
        string kind,
        string name,
        out SyntaxNode updatedRoot)
    {
        updatedRoot = root;
        foreach (SyntaxTrivia trivia in target.GetLeadingTrivia())
        {
            if (!trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) &&
                !trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
            {
                continue;
            }

            if (trivia.GetStructure() is not DocumentationCommentTriviaSyntax docComment)
                continue;

            foreach (XmlNodeSyntax xmlNode in docComment.Content)
            {
                if (xmlNode is XmlEmptyElementSyntax emptyElem &&
                    emptyElem.Name.ToString() == "summary")
                {
                    string scaffoldText = $"<!-- scaffold -->Scaffold documentation for {Escape(kind)} {Escape(name)}.";
                    XmlElementSyntax filled = SyntaxFactory.XmlElement(
                        SyntaxFactory.XmlElementStartTag(SyntaxFactory.XmlName("summary")),
                        SyntaxFactory.SingletonList<XmlNodeSyntax>(SyntaxFactory.XmlText(scaffoldText)),
                        SyntaxFactory.XmlElementEndTag(SyntaxFactory.XmlName("summary")))
                        .WithTriviaFrom(emptyElem);

                    updatedRoot = root.ReplaceNode(emptyElem, filled);
                    return true;
                }

                if (xmlNode is XmlElementSyntax elem &&
                    elem.StartTag.Name.ToString() == "summary" &&
                    IsXmlElementTextEmpty(elem))
                {
                    string scaffoldText = $"<!-- scaffold -->Scaffold documentation for {Escape(kind)} {Escape(name)}.";
                    XmlElementSyntax filled = elem
                        .WithContent(SyntaxFactory.SingletonList<XmlNodeSyntax>(SyntaxFactory.XmlText(scaffoldText)));

                    updatedRoot = root.ReplaceNode(elem, filled);
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsXmlElementTextEmpty(XmlElementSyntax element)
    {
        foreach (XmlNodeSyntax child in element.Content)
        {
            if (child is not XmlTextSyntax textNode)
                return false;

            foreach (SyntaxToken token in textNode.TextTokens)
            {
                if (!string.IsNullOrWhiteSpace(token.ValueText))
                    return false;
            }
        }

        return true;
    }

    private static bool IsDocumentationTarget(SyntaxNode node) =>
        node is BaseTypeDeclarationSyntax or
            MethodDeclarationSyntax or
            ConstructorDeclarationSyntax or
            PropertyDeclarationSyntax or
            IndexerDeclarationSyntax or
            FieldDeclarationSyntax or
            EnumMemberDeclarationSyntax;

    private static string GetName(SyntaxNode node) =>
        node switch
        {
            BaseTypeDeclarationSyntax type => type.Identifier.ValueText,
            MethodDeclarationSyntax method => method.Identifier.ValueText,
            ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText,
            PropertyDeclarationSyntax property => property.Identifier.ValueText,
            IndexerDeclarationSyntax => "this",
            FieldDeclarationSyntax field => string.Join(", ", field.Declaration.Variables.Select(static variable => variable.Identifier.ValueText)),
            EnumMemberDeclarationSyntax member => member.Identifier.ValueText,
            _ => node.Kind().ToString()
        };

    private static string GetKind(SyntaxNode node) =>
        node switch
        {
            ClassDeclarationSyntax => "class",
            StructDeclarationSyntax => "struct",
            InterfaceDeclarationSyntax => "interface",
            RecordDeclarationSyntax => "record",
            EnumDeclarationSyntax => "enum",
            MethodDeclarationSyntax => "method",
            ConstructorDeclarationSyntax => "constructor",
            PropertyDeclarationSyntax => "property",
            IndexerDeclarationSyntax => "indexer",
            FieldDeclarationSyntax => "field",
            EnumMemberDeclarationSyntax => "enum value",
            _ => "member"
        };

    private static void AddParameterDocumentation(
        SyntaxNode target,
        string leadingText,
        List<string> generatedLines)
    {
        IEnumerable<ParameterSyntax>? parameters = target switch
        {
            MethodDeclarationSyntax method => method.ParameterList.Parameters,
            ConstructorDeclarationSyntax constructor => constructor.ParameterList.Parameters,
            IndexerDeclarationSyntax indexer => indexer.ParameterList.Parameters,
            _ => null
        };

        if (parameters is not null)
        {
            foreach (ParameterSyntax parameter in parameters)
            {
                string name = parameter.Identifier.ValueText;
                if (leadingText.Contains($"<param name=\"{name}\"", StringComparison.Ordinal))
                    continue;

                string type = Escape(parameter.Type?.ToString() ?? "unspecified");
                generatedLines.Add($"/// <param name=\"{name}\"><!-- scaffold -->Scaffold documentation for {type} parameter {Escape(name)}.</param>");
            }
        }
    }

    private static void AddTypeParameterDocumentation(
        SyntaxNode target,
        string leadingText,
        List<string> generatedLines)
    {
        TypeParameterListSyntax? typeParameters = target switch
        {
            TypeDeclarationSyntax type => type.TypeParameterList,
            MethodDeclarationSyntax method => method.TypeParameterList,
            _ => null
        };

        if (typeParameters is not null)
        {
            foreach (TypeParameterSyntax parameter in typeParameters.Parameters)
            {
                string name = parameter.Identifier.ValueText;
                if (!leadingText.Contains($"<typeparam name=\"{name}\"", StringComparison.Ordinal))
                    generatedLines.Add($"/// <typeparam name=\"{name}\"><!-- scaffold -->Scaffold documentation for type parameter {Escape(name)}.</typeparam>");
            }
        }
    }

    private static void AddReturnDocumentation(
        SyntaxNode target,
        string leadingText,
        List<string> generatedLines)
    {
        if (target is not MethodDeclarationSyntax method ||
            method.ReturnType is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword } ||
            leadingText.Contains("<returns>", StringComparison.Ordinal))
        {
            return;
        }

        generatedLines.Add($"/// <returns><!-- scaffold -->Scaffold documentation for the {Escape(method.ReturnType.ToString())} result.</returns>");
    }

    private static string Escape(string value) =>
        SecurityElement.Escape(value) ?? string.Empty;
}