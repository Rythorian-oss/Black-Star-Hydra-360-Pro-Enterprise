using BlackStarHydra360.Backup;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Frozen;

namespace BlackStarHydra360.Auditors;

/// <summary>
/// Deterministic Roslyn compiler-diagnostic healer for mismatched braces (CS1022, CS1519, CS1513)
/// and full method stub synthesizer with syntax verification.
/// </summary>
public static class RoslynSyntaxHealer
{
    private const int MaxHealPasses = 4;

    private static readonly CSharpParseOptions DefaultParseOptions = new(LanguageVersion.Preview);

    private static readonly FrozenSet<string> KnownValueTypes = new[]
    {
        "int", "long", "double", "float", "decimal", "bool", "byte", "sbyte",
        "short", "ushort", "uint", "ulong", "char", "nint", "nuint",
        "Guid", "DateTime", "DateTimeOffset", "TimeSpan", "DateOnly", "TimeOnly",
        "Half", "Int128", "UInt128", "CancellationToken", "IntPtr", "UIntPtr"
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// F-001: value types, ref structs and tuples cannot be null-checked. Emitting
    /// ThrowIfNull for any of them is CS1503 or CS0452 in the generated file.
    /// </summary>
    private static bool IsValueOrRefStructType(string typeName)
    {
        if (KnownValueTypes.Contains(typeName))
            return true;

        if (typeName.StartsWith('('))
            return true;

        ReadOnlySpan<string> shapes =
        [
            "Span<", "ReadOnlySpan<", "Memory<", "ReadOnlyMemory<",
            "KeyValuePair<", "Nullable<", "ValueTuple<", "ArraySegment<",
            "System.Span<", "System.ReadOnlySpan<", "System.Memory<",
            "System.ReadOnlyMemory<", "System.Nullable<", "System.ValueTuple<",
            "System.ArraySegment<", "System.Collections.Generic.KeyValuePair<",
        ];

        foreach (string shape in shapes)
        {
            if (typeName.StartsWith(shape, StringComparison.Ordinal))
                return true;
        }

        int lastDot = typeName.LastIndexOf('.');
        return lastDot >= 0
            && lastDot + 1 < typeName.Length
            && KnownValueTypes.Contains(typeName[(lastDot + 1)..]);
    }

    /// <summary>
    /// Repairs stray or missing curly braces using Roslyn compiler diagnostics,
    /// accepting each pass only if syntax error count strictly decreases.
    /// </summary>
    public static bool TryHealBraces(
        string sourceCode,
        out string healedCode,
        out List<string> actions,
        bool inspectBalancedSyntax = false)
    {
        healedCode = sourceCode;
        actions = [];

        if (string.IsNullOrWhiteSpace(sourceCode) ||
            (!inspectBalancedSyntax && !HasUnbalancedBraces(sourceCode)))
            return false;

        string working = sourceCode;
        string newline = DetectNewline(sourceCode);

        for (int pass = 0; pass < MaxHealPasses; pass++)
        {
            SyntaxTree tree = CSharpSyntaxTree.ParseText(working, DefaultParseOptions);
            List<Diagnostic> errors =
            [
                .. tree.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error)
            ];

            if (errors.Count == 0)
                break;

            Diagnostic? braceDiag = errors.FirstOrDefault(static d =>
                d.Id is "CS1022" or "CS1519" or "CS1513");

            if (braceDiag is null)
                break;

            string actionDesc = string.Empty;
            string? candidate = braceDiag.Id == "CS1519"
                ? TryRemoveOrphanedDuplicateSuppressFinalize(tree, working, braceDiag, out actionDesc)
                : null;
            candidate ??= braceDiag.Id switch
            {
                "CS1022" or "CS1519" => TryRemoveStrayCloseBrace(tree, working, braceDiag, out actionDesc),
                "CS1513" => TryInsertMissingCloseBrace(tree, working, braceDiag, newline, out actionDesc),
                _ => null
            };

            if (string.IsNullOrEmpty(candidate) || candidate == working)
                break;

            SyntaxTree verifyTree = CSharpSyntaxTree.ParseText(candidate, DefaultParseOptions);
            int newErrorCount = verifyTree.GetDiagnostics()
                .Count(static d => d.Severity == DiagnosticSeverity.Error);

            if (newErrorCount >= errors.Count)
                break;

            working = candidate;
            if (!string.IsNullOrEmpty(actionDesc))
                actions.Add(actionDesc);
        }

        if (working == sourceCode)
            return false;

        healedCode = working;
        return true;
    }

    /// <summary>
    /// Fast single-pass lexical check for mismatched '{' and '}' outside strings and comments.
    /// Avoids invoking Roslyn's parser on the 99%+ of files whose braces are already balanced.
    /// </summary>
    private static bool HasUnbalancedBraces(ReadOnlySpan<char> text)
    {
        int depth = 0;
        int i = 0;
        int len = text.Length;

        while (i < len)
        {
            char c = text[i];

            // Line comment //
            if (c == '/' && i + 1 < len && text[i + 1] == '/')
            {
                i += 2;
                while (i < len && text[i] != '\n')
                    i++;
                continue;
            }

            // Block comment /* ... */
            if (c == '/' && i + 1 < len && text[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < len && !(text[i] == '*' && text[i + 1] == '/'))
                    i++;
                i += 2;
                continue;
            }

            // Raw string literal """..."""
            if (c == '"' && i + 2 < len && text[i + 1] == '"' && text[i + 2] == '"')
            {
                int quoteCount = 3;
                i += 3;
                while (i < len && text[i] == '"')
                {
                    quoteCount++;
                    i++;
                }

                while (i < len)
                {
                    if (text[i] == '"')
                    {
                        int run = 0;
                        while (i < len && text[i] == '"')
                        {
                            run++;
                            i++;
                        }
                        if (run >= quoteCount)
                            break;
                    }
                    else
                    {
                        i++;
                    }
                }
                continue;
            }

            // Verbatim string @"..." or $@"..." or @$"..."
            if ((c == '@' && i + 1 < len && text[i + 1] == '"') ||
                (c == '$' && i + 2 < len && text[i + 1] == '@' && text[i + 2] == '"') ||
                (c == '@' && i + 2 < len && text[i + 1] == '$' && text[i + 2] == '"'))
            {
                while (i < len && text[i] != '"')
                    i++;
                i++; // skip opening "
                while (i < len)
                {
                    if (text[i] == '"')
                    {
                        if (i + 1 < len && text[i + 1] == '"')
                        {
                            i += 2;
                            continue;
                        }
                        i++;
                        break;
                    }
                    i++;
                }
                continue;
            }

            // Regular / interpolated string "..."
            if (c == '"')
            {
                i++;
                while (i < len)
                {
                    if (text[i] == '\\')
                    {
                        i += 2;
                        continue;
                    }
                    if (text[i] == '"')
                    {
                        i++;
                        break;
                    }
                    i++;
                }
                continue;
            }

            // Char literal '.'
            if (c == '\'')
            {
                i++;
                while (i < len)
                {
                    if (text[i] == '\\')
                    {
                        i += 2;
                        continue;
                    }
                    if (text[i] == '\'')
                    {
                        i++;
                        break;
                    }
                    i++;
                }
                continue;
            }

            if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth < 0)
                    return true;
            }

            i++;
        }

        return depth != 0;
    }

    private static string? TryRemoveStrayCloseBrace(
        SyntaxTree tree,
        string source,
        Diagnostic diag,
        out string actionDesc)
    {
        actionDesc = string.Empty;
        SyntaxNode root = tree.GetRoot();
        int pos = Math.Clamp(diag.Location.SourceSpan.Start, 0, Math.Max(0, source.Length - 1));
        SyntaxToken token = root.FindToken(pos);

        if (!token.IsKind(SyntaxKind.CloseBraceToken))
        {
            token = root.DescendantTokens()
                .Where(static t => t.IsKind(SyntaxKind.CloseBraceToken))
                .OrderBy(t => Math.Abs(t.SpanStart - pos))
                .FirstOrDefault();
        }

        if (!token.IsKind(SyntaxKind.CloseBraceToken))
            return null;

        int line = token.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
        int removeStart = token.SpanStart;
        int removeEnd = token.Span.End;

        int lineStart = source.LastIndexOf('\n', Math.Max(0, removeStart - 1));
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        int lineEnd = source.IndexOf('\n', removeEnd);
        lineEnd = lineEnd < 0 ? source.Length : lineEnd + 1;

        string fullLine = source[lineStart..lineEnd];
        if (fullLine.Trim() == "}")
        {
            removeStart = lineStart;
            removeEnd = lineEnd;
        }

        actionDesc = $"Removed unmatched closing brace '}}' at line {line} ({diag.Id})";
        return source.Remove(removeStart, removeEnd - removeStart);
    }

    private static string? TryRemoveOrphanedDuplicateSuppressFinalize(
        SyntaxTree tree,
        string source,
        Diagnostic diag,
        out string actionDesc)
    {
        actionDesc = string.Empty;
        const string duplicateCall = "GC.SuppressFinalize(this);";
        int position = Math.Clamp(diag.Location.SourceSpan.Start, 0, source.Length);
        int lineStart = source.LastIndexOf('\n', Math.Max(0, position - 1));
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        int lineEnd = source.IndexOf('\n', position);
        lineEnd = lineEnd < 0 ? source.Length : lineEnd;
        int callStart = source.IndexOf(duplicateCall, lineStart, lineEnd - lineStart, StringComparison.Ordinal);
        if (callStart < 0)
            return null;

        int callEnd = callStart + duplicateCall.Length;
        if (position < callStart || position >= callEnd)
            return null;

        ClassDeclarationSyntax? containingClass = tree.GetRoot()
            .DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .Where(type => type.FullSpan.Start <= callStart && type.FullSpan.End >= callEnd)
            .OrderBy(type => type.Span.Length)
            .FirstOrDefault();
        if (containingClass is null)
            return null;

        MethodDeclarationSyntax? disposeMethod = containingClass.Members
            .OfType<MethodDeclarationSyntax>()
            .Where(method =>
                method.Identifier.ValueText == "Dispose" &&
                method.Body is not null &&
                method.Body.CloseBraceToken.Span.End <= callStart &&
                method.Body.DescendantNodes()
                    .OfType<InvocationExpressionSyntax>()
                    .Any(IsSuppressFinalizeInvocation))
            .OrderByDescending(static method => method.SpanStart)
            .FirstOrDefault();
        if (disposeMethod?.Body is not { } disposeBody)
            return null;

        int closeBraceEnd = disposeBody.CloseBraceToken.Span.End;
        int closeBraceLineStart = source.LastIndexOf('\n', Math.Max(0, closeBraceEnd - 1));
        int callLineStart = source.LastIndexOf('\n', Math.Max(0, callStart - 1));
        if (closeBraceLineStart != callLineStart)
            return null;

        foreach (char character in source.AsSpan(closeBraceEnd, callStart - closeBraceEnd))
        {
            if (character is not (' ' or '\t'))
                return null;
        }

        int line = tree.GetLineSpan(new Microsoft.CodeAnalysis.Text.TextSpan(callStart, callEnd - callStart))
            .StartLinePosition.Line + 1;
        actionDesc = $"Removed duplicate orphaned GC.SuppressFinalize(this) call at line {line}";
        return source.Remove(closeBraceEnd, callEnd - closeBraceEnd);
    }

    private static bool IsSuppressFinalizeInvocation(InvocationExpressionSyntax invocation)
    {
        string methodName = invocation.Expression.ToString();
        return (methodName is "GC.SuppressFinalize" or "System.GC.SuppressFinalize") &&
               invocation.ArgumentList.Arguments.Count == 1 &&
               invocation.ArgumentList.Arguments[0].Expression.IsKind(SyntaxKind.ThisExpression);
    }

    private static string? TryInsertMissingCloseBrace(
        SyntaxTree tree,
        string source,
        Diagnostic diag,
        string newline,
        out string actionDesc)
    {
        actionDesc = string.Empty;
        SyntaxNode root = tree.GetRoot();
        int pos = Math.Clamp(diag.Location.SourceSpan.Start, 0, Math.Max(0, source.Length - 1));
        SyntaxToken token = root.FindToken(pos);

        SyntaxNode? unclosedOwner = token.Parent?
            .AncestorsAndSelf()
            .FirstOrDefault(static n => n is BlockSyntax or BaseTypeDeclarationSyntax or BaseNamespaceDeclarationSyntax);

        string indent = string.Empty;
        if (unclosedOwner is not null)
        {
            SyntaxTrivia ws = unclosedOwner.GetLeadingTrivia()
                .LastOrDefault(static t => t.IsKind(SyntaxKind.WhitespaceTrivia));
            indent = ws.ToString();
        }

        int insertPos = Math.Clamp(diag.Location.SourceSpan.Start, 0, source.Length);
        int line = diag.Location.GetMappedLineSpan().StartLinePosition.Line + 1;
        string insertion = $"{newline}{indent}}}{newline}";

        actionDesc = $"Inserted missing closing brace '}}' at line {line} ({diag.Id})";
        return source.Insert(insertPos, insertion);
    }

    /// <summary>
    /// Synthesizes a complete, guarded method implementation for an unimplemented method stub
    /// at the specified line number, validating syntax before returning.
    /// </summary>
    public static bool TrySynthesizeMethodAtLine(
        string sourceCode,
        int lineNumber,
        out string updatedCode,
        out string methodName)
    {
        updatedCode = sourceCode;
        methodName = string.Empty;

        if (string.IsNullOrWhiteSpace(sourceCode) || lineNumber < 1)
            return false;

        SyntaxTree tree = CSharpSyntaxTree.ParseText(sourceCode, DefaultParseOptions);
        int baselineSyntaxErrors = tree.GetDiagnostics().Count(static d => d.Severity == DiagnosticSeverity.Error);
        SyntaxNode root = tree.GetRoot();

        MethodDeclarationSyntax? method = root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(m =>
            {
                FileLinePositionSpan span = m.GetLocation().GetMappedLineSpan();
                int start = span.StartLinePosition.Line + 1;
                int end = span.EndLinePosition.Line + 1;
                return lineNumber >= start && lineNumber <= end;
            });

        if (method is null)
            return false;

        bool isNotImplementedBody =
            (method.Body is not null &&
             method.Body.Statements.Count == 1 &&
             method.Body.Statements[0] is ThrowStatementSyntax ts &&
             ts.Expression?.ToString().Contains("NotImplementedException", StringComparison.Ordinal) == true) ||
            (method.ExpressionBody is not null &&
             method.ExpressionBody.Expression is ThrowExpressionSyntax te &&
             te.Expression.ToString().Contains("NotImplementedException", StringComparison.Ordinal));

        if (!isNotImplementedBody)
            return false;

        methodName = method.Identifier.Text;
        string newline = DetectNewline(sourceCode);
        string indent = method.GetLeadingTrivia()
            .LastOrDefault(static t => t.IsKind(SyntaxKind.WhitespaceTrivia))
            .ToString();
        string bodyIndent = indent + "    ";

        List<string> statements = [];

        // 1. Initialize any 'out' parameters first so CS0177 is never raised
        foreach (ParameterSyntax param in method.ParameterList.Parameters)
        {
            string pName = param.Identifier.Text;
            if (param.Modifiers.Any(SyntaxKind.OutKeyword))
            {
                statements.Add($"{bodyIndent}{pName} = default!;");
                continue;
            }

            string pType = param.Type?.ToString() ?? string.Empty;
            bool hasNullDefault = param.Default?.Value.ToString() is "null" or "default";

            if (!string.IsNullOrEmpty(pType) &&
                !pType.EndsWith('?') &&
                !hasNullDefault &&
                !IsValueOrRefStructType(pType))
            {
                statements.Add($"{bodyIndent}ArgumentNullException.ThrowIfNull({pName});");
            }

            if (pType is "CancellationToken" or "System.Threading.CancellationToken")
            {
                statements.Add($"{bodyIndent}{pName}.ThrowIfCancellationRequested();");
            }
        }

        // 2. Synthesize deterministic return statement matching return type & async modifier
        string returnType = method.ReturnType.ToString();
        bool isAsync = method.Modifiers.Any(SyntaxKind.AsyncKeyword);
        string? returnStmt = BuildReturnStatement(returnType, isAsync, bodyIndent);
        if (returnStmt is not null)
            statements.Add(returnStmt);

        string blockText = "{" + newline + string.Join(newline, statements) + newline + indent + "}";
        if (SyntaxFactory.ParseStatement(blockText, options: DefaultParseOptions) is not BlockSyntax synthesizedBody ||
            synthesizedBody.ContainsDiagnostics)
        {
            return false;
        }

        SyntaxTrivia trailingLineBreak = newline == "\r\n"
            ? SyntaxFactory.CarriageReturnLineFeed
            : SyntaxFactory.LineFeed;

        MethodDeclarationSyntax updatedMethod = method
            .WithExpressionBody(null)
            .WithSemicolonToken(default)
            .WithBody(synthesizedBody.WithTrailingTrivia(trailingLineBreak));

        string candidate = root.ReplaceNode(method, updatedMethod).ToFullString();
        SyntaxTree verifyTree = CSharpSyntaxTree.ParseText(candidate, DefaultParseOptions);
        int candidateSyntaxErrors = verifyTree.GetDiagnostics().Count(static d => d.Severity == DiagnosticSeverity.Error);
        if (candidateSyntaxErrors > baselineSyntaxErrors)
        {
            AppLogger.Warning($"RoslynSyntaxHealer aborted method synthesis for '{methodName}' due to syntax error.");
            return false;
        }

        updatedCode = candidate;
        return true;
    }

    private static string DetectNewline(string source) =>
        source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    private static string? BuildReturnStatement(string returnType, bool isAsync, string indent)
    {
        if (returnType == "void")
            return null;

        if (returnType == "Task")
            return isAsync ? $"{indent}await Task.CompletedTask;" : $"{indent}return Task.CompletedTask;";

        if (returnType == "ValueTask")
            return isAsync ? $"{indent}await ValueTask.CompletedTask;" : $"{indent}return ValueTask.CompletedTask;";

        if (returnType.StartsWith("IAsyncEnumerable<", StringComparison.Ordinal) && returnType.EndsWith('>'))
            return isAsync ? $"{indent}yield break;" : $"{indent}return System.Linq.AsyncEnumerable.Empty<{returnType[17..^1].Trim()}>();";

        if (returnType.StartsWith("Task<", StringComparison.Ordinal) && returnType.EndsWith('>'))
        {
            string inner = returnType[5..^1].Trim();
            string defaultVal = DefaultLiteralForType(inner);
            return isAsync
                ? $"{indent}return await Task.FromResult({defaultVal});"
                : $"{indent}return Task.FromResult({defaultVal});";
        }

        if (returnType.StartsWith("ValueTask<", StringComparison.Ordinal) && returnType.EndsWith('>'))
        {
            string inner = returnType[10..^1].Trim();
            string defaultVal = DefaultLiteralForType(inner);
            return isAsync
                ? $"{indent}return await ValueTask.FromResult({defaultVal});"
                : $"{indent}return ValueTask.FromResult({defaultVal});";
        }

        return $"{indent}return {DefaultLiteralForType(returnType)};";
    }

    private static string DefaultLiteralForType(string typeName)
    {
        if (typeName.EndsWith('?'))
            return "null";

        return typeName switch
        {
            "string" => "string.Empty",
            "bool" => "false",
            "int" or "long" or "short" or "byte" or "sbyte" or "ushort" or "uint" or "ulong" or "nint" or "nuint" => "0",
            "double" => "0d",
            "float" => "0f",
            "decimal" => "0m",
            "char" => "'\\0'",
            _ when typeName.EndsWith("[]", StringComparison.Ordinal) => "[]",
            _ when typeName.StartsWith("IReadOnlyList<", StringComparison.Ordinal) ||
                   typeName.StartsWith("IReadOnlyCollection<", StringComparison.Ordinal) ||
                   typeName.StartsWith("IEnumerable<", StringComparison.Ordinal) ||
                   typeName.StartsWith("List<", StringComparison.Ordinal) ||
                   typeName.StartsWith("IList<", StringComparison.Ordinal) => "[]",
            _ => "default!"
        };
    }
}