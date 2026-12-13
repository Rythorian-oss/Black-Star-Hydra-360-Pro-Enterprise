using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using System.Text.Json;

namespace BlackStarHydra360.Auditors;

internal enum UsingDirectivePlacement
{
    OutsideNamespace,
    InsideNamespace,
    Preserve
}

internal static class UsingDirectiveHoister
{
    private const string PlacementOption = "csharp_using_directive_placement";
    private const string StyleCopPlacementOption = "stylecop.ordering.usingDirectivesPlacement";
    private const string DefaultEditorConfig = """
        is_global = true
        csharp_using_directive_placement = outside_namespace:warning
        stylecop.ordering.usingDirectivesPlacement = outsideNamespace
        """;

    public static async Task<UsingDirectivePlacement> GetPlacementForFileAsync(
        string filePath,
        string sourceCode,
        CancellationToken ct)
    {
        string fullPath = Path.GetFullPath(filePath);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("A source file path must have a parent directory.", nameof(filePath));
        ProjectId projectId = ProjectId.CreateNewId();
        DocumentId sourceDocumentId = DocumentId.CreateNewId(projectId, fullPath);

        using AdhocWorkspace workspace = new();
        ProjectInfo projectInfo = ProjectInfo.Create(
            projectId,
            VersionStamp.Create(),
            "HydraUsingPlacement",
            "HydraUsingPlacement",
            LanguageNames.CSharp,
            filePath: Path.Combine(directory, "HydraUsingPlacement.csproj"),
            parseOptions: new CSharpParseOptions(LanguageVersion.Preview));

        Solution solution = workspace.CurrentSolution
            .AddProject(projectInfo)
            .AddDocument(
                sourceDocumentId,
                Path.GetFileName(fullPath),
                SourceText.From(sourceCode),
                filePath: fullPath);
        solution = AddEditorConfigDocuments(
            solution,
            projectId,
            fullPath,
            DefaultEditorConfig);
        if (!workspace.TryApplyChanges(solution))
            throw new InvalidOperationException($"Could not load editorconfig settings for '{fullPath}'.");

        Document document = workspace.CurrentSolution.GetDocument(sourceDocumentId)
            ?? throw new InvalidOperationException($"Could not resolve the source document for '{fullPath}'.");
        SyntaxTree tree = await document.GetSyntaxTreeAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Could not parse the source document for '{fullPath}'.");
        return GetPlacement(
            document.Project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GetOptions(tree),
            fullPath);
    }

    public static async Task<UsingDirectivePlacement> GetPlacementForDocumentAsync(
        Document document,
        string filePath,
        CancellationToken ct)
    {
        SyntaxTree tree = await document.GetSyntaxTreeAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Could not parse the source document for '{filePath}'.");
        return GetPlacement(
            document.Project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GetOptions(tree),
            filePath);
    }

    public static UsingDirectivePlacement GetPlacement(AnalyzerConfigOptions options, string filePath)
    {
        UsingDirectivePlacement editorConfigPlacement = UsingDirectivePlacement.OutsideNamespace;
        if (options.TryGetValue(PlacementOption, out string? configuredValue) &&
            TryParsePlacementValue(configuredValue, out UsingDirectivePlacement parsedPlacement))
        {
            editorConfigPlacement = parsedPlacement;
        }
        else if (options.TryGetValue(StyleCopPlacementOption, out string? styleCopOptionValue) &&
                 TryParsePlacementValue(styleCopOptionValue, out UsingDirectivePlacement parsedStyleCopPlacement))
        {
            editorConfigPlacement = parsedStyleCopPlacement;
        }

        return GetStyleCopPlacement(filePath) ?? editorConfigPlacement;
    }

    private static bool TryParsePlacementValue(string? rawValue, out UsingDirectivePlacement placement)
    {
        placement = UsingDirectivePlacement.OutsideNamespace;
        if (string.IsNullOrWhiteSpace(rawValue))
            return false;

        string value = rawValue.Trim().Trim('"');
        int severitySeparator = value.IndexOf(':');
        if (severitySeparator >= 0)
            value = value[..severitySeparator].Trim();

        string normalized = new(
            value.Where(char.IsLetterOrDigit)
                .Select(char.ToLowerInvariant)
                .ToArray());

        if (string.Equals(normalized, "insidenamespace", StringComparison.Ordinal))
        {
            placement = UsingDirectivePlacement.InsideNamespace;
            return true;
        }

        if (string.Equals(normalized, "outsidenamespace", StringComparison.Ordinal))
        {
            placement = UsingDirectivePlacement.OutsideNamespace;
            return true;
        }

        if (string.Equals(normalized, "preserve", StringComparison.Ordinal))
        {
            placement = UsingDirectivePlacement.Preserve;
            return true;
        }

        return false;
    }

    private static UsingDirectivePlacement? GetStyleCopPlacement(string filePath)
    {
        string fullPath = Path.GetFullPath(filePath);
        string? directory = Path.GetDirectoryName(fullPath);
        while (!string.IsNullOrEmpty(directory))
        {
            string configPath = Path.Combine(directory, "stylecop.json");
            if (File.Exists(configPath))
                return GetStyleCopPlacementFromConfig(configPath);

            directory = Path.GetDirectoryName(directory);
        }

        return null;
    }

    private static UsingDirectivePlacement? GetStyleCopPlacementFromConfig(string configPath)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(configPath));
        JsonElement root = document.RootElement;
        if (!root.TryGetProperty("settings", out JsonElement settings) ||
            !settings.TryGetProperty("orderingRules", out JsonElement orderingRules) ||
            !orderingRules.TryGetProperty("usingDirectivesPlacement", out JsonElement placement) ||
            placement.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return TryParsePlacementValue(placement.GetString(), out UsingDirectivePlacement parsed)
            ? parsed
            : null;
    }

    public static Solution AddEditorConfigDocuments(
        Solution solution,
        ProjectId projectId,
        string sourcePath,
        string fallbackConfig)
    {
        string fullPath = Path.GetFullPath(sourcePath);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("A source file path must have a parent directory.", nameof(sourcePath));
        string fallbackPath = Path.Combine(directory, ".hydra-global.editorconfig");
        solution = solution.AddAnalyzerConfigDocument(
            DocumentId.CreateNewId(projectId, fallbackPath),
            Path.GetFileName(fallbackPath),
            SourceText.From(fallbackConfig),
            filePath: fallbackPath);

        foreach (string configPath in FindAncestorEditorConfigs(directory).Reverse())
        {
            solution = solution.AddAnalyzerConfigDocument(
                DocumentId.CreateNewId(projectId, configPath),
                Path.GetFileName(configPath),
                SourceText.From(File.ReadAllText(configPath)),
                filePath: configPath);
        }

        return solution;
    }

    public static IReadOnlyList<string> FindAncestorEditorConfigs(string startDirectory)
    {
        List<string> paths = [];
        string? directory = Path.GetFullPath(startDirectory);

        while (!string.IsNullOrEmpty(directory))
        {
            string candidate = Path.Combine(directory, ".editorconfig");
            if (File.Exists(candidate))
                paths.Add(candidate);

            directory = Path.GetDirectoryName(directory);
        }

        return paths;
    }

    public static string Normalize(string source, UsingDirectivePlacement placement)
    {
        if (placement != UsingDirectivePlacement.OutsideNamespace || string.IsNullOrEmpty(source))
            return source;

        SyntaxTree tree = CSharpSyntaxTree.ParseText(
            source,
            new CSharpParseOptions(LanguageVersion.Preview));
        if (tree.GetRoot() is not CompilationUnitSyntax original)
            return source;

        string newLine = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        bool hasCompilationUnitUsings = original.Usings.Count > 0;
        SyntaxTriviaList fileLeadingTrivia = hasCompilationUnitUsings
            ? []
            : original.GetLeadingTrivia();
        CompilationUnitSyntax updated = hasCompilationUnitUsings
            ? original
            : original.WithoutLeadingTrivia();
        SyntaxTrivia[] conditionalDirectives = updated.DescendantTrivia(descendIntoTrivia: true)
            .Where(static trivia => trivia.GetStructure() is DirectiveTriviaSyntax directive &&
                directive.Kind() is SyntaxKind.IfDirectiveTrivia or
                    SyntaxKind.ElifDirectiveTrivia or
                    SyntaxKind.ElseDirectiveTrivia or
                    SyntaxKind.EndIfDirectiveTrivia)
            .OrderBy(static trivia => trivia.SpanStart)
            .ToArray();

        List<BaseNamespaceDeclarationSyntax> allNamespaces =
        [
            .. updated.DescendantNodes()
                .OfType<BaseNamespaceDeclarationSyntax>()
        ];
        if (allNamespaces.Count == 0)
            return source;

        List<BaseNamespaceDeclarationSyntax> namespacesWithUsings =
        [
            .. allNamespaces.Where(static declaration => declaration.Usings.Count > 0)
        ];

        List<UsingDirectiveSyntax> collected = [];
        HashSet<string> equivalentDirectives = new(StringComparer.Ordinal);

        foreach (UsingDirectiveSyntax directive in updated.Usings)
        {
            string key = GetDirectiveKey(directive);
            if (!equivalentDirectives.Add(key))
                continue;

            UsingDirectiveSyntax normalized = directive.WithTrailingTrivia(
                NormalizeTrailingTrivia(directive.GetTrailingTrivia(), newLine));
            collected.Add(normalized);
        }

        Dictionary<BaseNamespaceDeclarationSyntax, SyntaxList<UsingDirectiveSyntax>> retainedUsings = [];
        Dictionary<BaseNamespaceDeclarationSyntax, SyntaxTriviaList> memberTriviaToCarry = [];
        List<SyntaxTrivia> fileTrailingTriviaToCarry = [];

        foreach (BaseNamespaceDeclarationSyntax declaration in namespacesWithUsings)
        {
            List<UsingDirectiveSyntax> retained = [];
            List<SyntaxTrivia> pendingTrivia = [];

            foreach (UsingDirectiveSyntax directive in declaration.Usings)
            {
                if (!TryPrepareDirectiveForHoist(
                        directive,
                        conditionalDirectives,
                        out UsingDirectiveSyntax preparedDirective,
                        out IReadOnlyList<SyntaxTrivia> detachedConditionalTrivia))
                {
                    UsingDirectiveSyntax retainedDirective = directive;
                    if (pendingTrivia.Count > 0)
                    {
                        SyntaxTriviaList combinedLeading = NormalizeLeadingTrivia(
                            [.. pendingTrivia, .. directive.GetLeadingTrivia()],
                            newLine);
                        retainedDirective = directive.WithLeadingTrivia(combinedLeading);
                        pendingTrivia.Clear();
                    }

                    retained.Add(retainedDirective);
                    continue;
                }

                if (detachedConditionalTrivia.Count > 0)
                    pendingTrivia.AddRange(detachedConditionalTrivia);

                string key = GetDirectiveKey(preparedDirective);
                if (!equivalentDirectives.Add(key))
                {
                    pendingTrivia.AddRange(GetMeaningfulTrivia(preparedDirective));
                    continue;
                }

                SyntaxTriviaList leading = NormalizeLeadingTrivia(preparedDirective.GetLeadingTrivia(), newLine);
                if (pendingTrivia.Count > 0)
                {
                    leading = NormalizeLeadingTrivia(
                        [.. pendingTrivia, .. preparedDirective.GetLeadingTrivia()],
                        newLine);
                    pendingTrivia.Clear();
                }

                if (collected.Count == 0 && fileLeadingTrivia.Count > 0)
                    leading = NormalizeLeadingTrivia(fileLeadingTrivia.AddRange(leading), newLine);

                UsingDirectiveSyntax moved = preparedDirective
                    .WithLeadingTrivia(leading)
                    .WithTrailingTrivia(NormalizeTrailingTrivia(preparedDirective.GetTrailingTrivia(), newLine));
                collected.Add(moved);
            }

            if (pendingTrivia.Count > 0)
            {
                if (declaration.Members.Count > 0)
                {
                    memberTriviaToCarry.Add(
                        declaration,
                        NormalizeLeadingTrivia(SyntaxFactory.TriviaList(pendingTrivia), newLine));
                }
                else
                {
                    fileTrailingTriviaToCarry.AddRange(
                        NormalizeLeadingTrivia(SyntaxFactory.TriviaList(pendingTrivia), newLine));
                }
            }

            retainedUsings.Add(declaration, SyntaxFactory.List(retained));
        }

        if (collected.Count == 0 && retainedUsings.All(static pair => pair.Value.Count ==
                pair.Key.Usings.Count))
            return source;

        List<UsingDirectiveSyntax> orderedDirectives =
        [
            .. collected
                .Select((directive, index) => (directive, index))
                .OrderBy(static pair => pair.directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) ? 0 : 1)
                .ThenBy(static pair => pair.index)
                .Select(static pair => pair.directive)
        ];

        if (namespacesWithUsings.Count > 0)
        {
            updated = updated.ReplaceNodes(
                namespacesWithUsings,
                (originalDeclaration, declaration) =>
                {
                    SyntaxList<UsingDirectiveSyntax> nextUsings = retainedUsings[originalDeclaration];
                    BaseNamespaceDeclarationSyntax updatedDeclaration =
                        declaration.WithUsings(nextUsings);
                    if (updatedDeclaration.Members.Count > 0)
                    {
                        SyntaxList<MemberDeclarationSyntax> members = updatedDeclaration.Members;
                        MemberDeclarationSyntax firstMember = members[0];
                        SyntaxTriviaList updatedMemberLeading = firstMember.GetLeadingTrivia();

                        if (memberTriviaToCarry.TryGetValue(originalDeclaration, out SyntaxTriviaList carriedTrivia))
                            updatedMemberLeading = carriedTrivia.AddRange(updatedMemberLeading);

                        if (updatedDeclaration is FileScopedNamespaceDeclarationSyntax &&
                            nextUsings.Count == 0 &&
                            !StartsWithBlankLine(updatedMemberLeading))
                        {
                            updatedMemberLeading = SyntaxFactory.TriviaList(SyntaxFactory.EndOfLine(newLine))
                                .AddRange(updatedMemberLeading);
                        }

                        if (updatedMemberLeading != firstMember.GetLeadingTrivia())
                        {
                            members = members.Replace(
                                firstMember,
                                firstMember.WithLeadingTrivia(updatedMemberLeading));
                            updatedDeclaration = updatedDeclaration.WithMembers(members);
                        }
                    }

                    return updatedDeclaration;
                });
        }

        if (updated.Members.Count > 0)
        {
            MemberDeclarationSyntax firstMember = updated.Members[0];
            SyntaxTriviaList memberTrivia = NormalizeLeadingTrivia(firstMember.GetLeadingTrivia(), newLine);
            firstMember = firstMember.WithLeadingTrivia(
                SyntaxFactory.TriviaList(SyntaxFactory.EndOfLine(newLine))
                    .AddRange(memberTrivia));
            updated = updated.ReplaceNode(updated.Members[0], firstMember);
        }

        updated = updated.WithUsings(SyntaxFactory.List(orderedDirectives));
        if (fileTrailingTriviaToCarry.Count > 0)
        {
            SyntaxTriviaList trailingTrivia = NormalizeLeadingTrivia(
                    SyntaxFactory.TriviaList(fileTrailingTriviaToCarry),
                    newLine)
                .AddRange(updated.EndOfFileToken.LeadingTrivia);
            updated = updated.WithEndOfFileToken(
                updated.EndOfFileToken.WithLeadingTrivia(trailingTrivia));
        }

        return updated.ToFullString();
    }

    private static bool StartsWithBlankLine(SyntaxTriviaList triviaList)
    {
        int eolCount = 0;
        foreach (SyntaxTrivia trivia in triviaList)
        {
            if (trivia.IsKind(SyntaxKind.WhitespaceTrivia))
                continue;
            if (trivia.IsKind(SyntaxKind.EndOfLineTrivia))
            {
                eolCount++;
                if (eolCount >= 2)
                    return true;
                continue;
            }
            break;
        }

        return false;
    }

    private static string GetDirectiveKey(UsingDirectiveSyntax directive) =>
        $"{directive.GlobalKeyword.Text}|{directive.StaticKeyword.Text}|{directive.Alias?.Name.Identifier.ValueText}|{directive.Name?.WithoutTrivia().ToString()}";

    private static IEnumerable<SyntaxTrivia> GetMeaningfulTrivia(UsingDirectiveSyntax directive) =>
        directive.DescendantTrivia(descendIntoTrivia: true)
            .Where(static trivia =>
                !trivia.IsKind(SyntaxKind.WhitespaceTrivia) &&
                !trivia.IsKind(SyntaxKind.EndOfLineTrivia));

    private static bool TryPrepareDirectiveForHoist(
        UsingDirectiveSyntax directive,
        IReadOnlyList<SyntaxTrivia> allConditionalDirectives,
        out UsingDirectiveSyntax preparedDirective,
        out IReadOnlyList<SyntaxTrivia> detachedLeadingConditionals)
    {
        preparedDirective = directive;
        detachedLeadingConditionals = [];

        int depthBeforeFullSpan = 0;
        foreach (SyntaxTrivia trivia in allConditionalDirectives)
        {
            if (trivia.SpanStart >= directive.FullSpan.Start)
                break;

            if (trivia.GetStructure() is DirectiveTriviaSyntax structure &&
                !UpdateConditionalDepth(structure, ref depthBeforeFullSpan))
            {
                return false;
            }
        }

        // If an #if block opened before this directive and closes inside this directive's leading trivia
        // (e.g., #endif immediately above the using), keep that closing #endif inside the namespace so the
        // using directive itself can still be hoisted safely.
        if (depthBeforeFullSpan > 0)
        {
            SyntaxTriviaList leading = directive.GetLeadingTrivia();
            int depth = depthBeforeFullSpan;
            int lastClosingTriviaIndex = -1;

            for (int i = 0; i < leading.Count; i++)
            {
                if (leading[i].GetStructure() is DirectiveTriviaSyntax structure)
                {
                    if (!UpdateConditionalDepth(structure, ref depth))
                        return false;

                    if (depth == 0)
                    {
                        lastClosingTriviaIndex = i;
                        break;
                    }
                }
            }

            if (depth != 0 || lastClosingTriviaIndex < 0)
                return false;

            int splitEnd = lastClosingTriviaIndex + 1;
            if (splitEnd < leading.Count && leading[splitEnd].IsKind(SyntaxKind.EndOfLineTrivia))
                splitEnd++;

            detachedLeadingConditionals = [.. leading.Take(splitEnd)];
            preparedDirective = directive.WithLeadingTrivia(SyntaxFactory.TriviaList(leading.Skip(splitEnd)));
        }

        int internalDepth = 0;
        foreach (SyntaxTrivia trivia in allConditionalDirectives)
        {
            if (trivia.SpanStart < preparedDirective.FullSpan.Start)
                continue;
            if (trivia.SpanStart >= preparedDirective.FullSpan.End)
                break;

            if (trivia.GetStructure() is DirectiveTriviaSyntax structure &&
                !UpdateConditionalDepth(structure, ref internalDepth))
            {
                return false;
            }
        }

        return internalDepth == 0;
    }

    private static bool UpdateConditionalDepth(DirectiveTriviaSyntax directive, ref int depth)
    {
        switch (directive.Kind())
        {
            case SyntaxKind.IfDirectiveTrivia:
                depth++;
                return true;
            case SyntaxKind.ElifDirectiveTrivia:
            case SyntaxKind.ElseDirectiveTrivia:
                return depth > 0;
            case SyntaxKind.EndIfDirectiveTrivia:
                if (depth == 0)
                    return false;
                depth--;
                return true;
            default:
                return true;
        }
    }

    private static SyntaxTriviaList NormalizeLeadingTrivia(SyntaxTriviaList source, string newLine)
    {
        List<SyntaxTrivia> normalized = [];

        foreach (SyntaxTrivia trivia in source)
        {
            if (trivia.IsKind(SyntaxKind.WhitespaceTrivia))
                continue;

            if (trivia.IsKind(SyntaxKind.EndOfLineTrivia))
            {
                if (normalized.Count > 0 &&
                    !normalized[^1].IsKind(SyntaxKind.EndOfLineTrivia))
                {
                    normalized.Add(SyntaxFactory.EndOfLine(newLine));
                }

                continue;
            }

            if (normalized.Count > 0 &&
                !normalized[^1].IsKind(SyntaxKind.EndOfLineTrivia) &&
                trivia.GetStructure() is DirectiveTriviaSyntax)
            {
                normalized.Add(SyntaxFactory.EndOfLine(newLine));
            }

            normalized.Add(trivia);

            if (trivia.GetStructure() is DirectiveTriviaSyntax ||
                trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) ||
                trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia))
            {
                normalized.Add(SyntaxFactory.EndOfLine(newLine));
            }
            else if (trivia.IsKind(SyntaxKind.MultiLineCommentTrivia))
            {
                normalized.Add(SyntaxFactory.Space);
            }
        }

        while (normalized.Count > 0 &&
               normalized[^1].IsKind(SyntaxKind.WhitespaceTrivia))
        {
            normalized.RemoveAt(normalized.Count - 1);
        }

        return SyntaxFactory.TriviaList(normalized);
    }

    private static SyntaxTriviaList NormalizeTrailingTrivia(SyntaxTriviaList source, string newLine)
    {
        List<SyntaxTrivia> normalized = [];

        for (int index = 0; index < source.Count; index++)
        {
            SyntaxTrivia trivia = source[index];
            if (trivia.IsKind(SyntaxKind.WhitespaceTrivia))
            {
                bool followedByComment = source.Skip(index + 1).Any(static next =>
                    next.IsKind(SyntaxKind.SingleLineCommentTrivia) ||
                    next.IsKind(SyntaxKind.MultiLineCommentTrivia));
                if (followedByComment &&
                    normalized.Count > 0 &&
                    !normalized[^1].IsKind(SyntaxKind.EndOfLineTrivia))
                {
                    normalized.Add(SyntaxFactory.Space);
                }

                continue;
            }

            if (trivia.IsKind(SyntaxKind.EndOfLineTrivia))
            {
                if (normalized.Count > 0 &&
                    !normalized[^1].IsKind(SyntaxKind.EndOfLineTrivia))
                {
                    normalized.Add(SyntaxFactory.EndOfLine(newLine));
                }

                continue;
            }

            if (trivia.GetStructure() is DirectiveTriviaSyntax &&
                normalized.Count > 0 &&
                !normalized[^1].IsKind(SyntaxKind.EndOfLineTrivia))
            {
                normalized.Add(SyntaxFactory.EndOfLine(newLine));
            }

            normalized.Add(trivia);
            if (trivia.GetStructure() is DirectiveTriviaSyntax ||
                trivia.IsKind(SyntaxKind.SingleLineCommentTrivia))
            {
                normalized.Add(SyntaxFactory.EndOfLine(newLine));
            }
        }

        while (normalized.Count > 0 &&
               normalized[^1].IsKind(SyntaxKind.WhitespaceTrivia))
        {
            normalized.RemoveAt(normalized.Count - 1);
        }

        if (normalized.Count == 0 ||
            !normalized[^1].IsKind(SyntaxKind.EndOfLineTrivia))
        {
            normalized.Add(SyntaxFactory.EndOfLine(newLine));
        }

        return SyntaxFactory.TriviaList(normalized);
    }
}