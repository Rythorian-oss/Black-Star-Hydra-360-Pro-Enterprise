using BlackStarHydra360.Backup;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Frozen;

namespace BlackStarHydra360.Auditors;

/// <summary>
/// Deterministic Roslyn AST code synthesizer that completes unfinished stubs
/// (NotImplementedException, empty TODO methods, uninitialized constructors)
/// and verifies syntax validity before committing changes.
/// </summary>
public static class RoslynCodeCompleter
{
    private const int LineDriftTolerance = 10;

    private static readonly CSharpParseOptions DefaultParseOptions = new(LanguageVersion.Preview);

    private static readonly FrozenSet<string> NonNullableValueTypes = new[]
    {
        "bool", "Boolean",
        "byte", "Byte", "sbyte", "SByte",
        "short", "Int16", "ushort", "UInt16",
        "int", "Int32", "uint", "UInt32",
        "long", "Int64", "ulong", "UInt64",
        "nint", "IntPtr", "nuint", "UIntPtr",
        "float", "Single", "double", "Double", "decimal", "Decimal",
        "char", "Char",
        "Guid", "DateTime", "DateTimeOffset", "DateOnly", "TimeOnly", "TimeSpan",
        "CancellationToken", "CancellationTokenRegistration",
        "Index", "Range",
        "Nullable", "Span", "ReadOnlySpan", "Memory", "ReadOnlyMemory",
        "ValueTask", "ValueTuple", "KeyValuePair",
        "FileLinePositionSpan", "TextSpan",
        "SyntaxToken", "SyntaxTrivia", "SyntaxTriviaList", "SyntaxTokenList",
        "Color", "Point", "Size", "Rectangle", "PointF", "SizeF", "RectangleF"
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary><!-- scaffold -->Scaffold documentation for method CompleteStubAtLine.</summary>
    /// <param name="sourceCode"><!-- scaffold -->Scaffold documentation for string parameter sourceCode.</param>
    /// <param name="targetLineNumber"><!-- scaffold -->Scaffold documentation for int parameter targetLineNumber.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the string result.</returns>
    public static string CompleteStubAtLine(string sourceCode, int targetLineNumber)
    {
        if (string.IsNullOrWhiteSpace(sourceCode) || targetLineNumber < 1)
            return sourceCode;

        SyntaxTree tree = CSharpSyntaxTree.ParseText(sourceCode, DefaultParseOptions);
        int baselineSyntaxErrors = tree.GetDiagnostics()
            .Count(static d => d.Severity is DiagnosticSeverity.Error);

        SyntaxNode root = tree.GetRoot();
        SyntaxNode? targetNode = FindStubNodeAtLine(root, targetLineNumber);
        if (targetNode is null)
            return sourceCode;

        string newLine = sourceCode.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        SyntaxNode? newRoot = targetNode switch
        {
            ThrowStatementSyntax throwStmt => ReplaceThrowStatement(root, throwStmt, newLine),
            ThrowExpressionSyntax throwExpr => ReplaceThrowExpression(root, throwExpr, newLine),
            MethodDeclarationSyntax emptyMethod => CompleteEmptyMethod(root, emptyMethod, newLine),
            ConstructorDeclarationSyntax emptyCtor => CompleteEmptyConstructor(root, emptyCtor, newLine),
            _ => null
        };

        if (newRoot is null)
            return sourceCode;

        string updatedCode = newRoot.ToFullString();
        if (string.Equals(updatedCode, sourceCode, StringComparison.Ordinal))
            return sourceCode;

        SyntaxTree verifyTree = CSharpSyntaxTree.ParseText(updatedCode, DefaultParseOptions);
        int candidateSyntaxErrors = verifyTree.GetDiagnostics()
            .Count(static d => d.Severity is DiagnosticSeverity.Error);

        if (candidateSyntaxErrors > baselineSyntaxErrors)
        {
            AppLogger.Warning($"RoslynCodeCompleter aborted rewrite at L{targetLineNumber} due to syntax validation check ({baselineSyntaxErrors} -> {candidateSyntaxErrors}).");
            return sourceCode;
        }

        return updatedCode;
    }

    private static SyntaxNode? FindStubNodeAtLine(SyntaxNode root, int line)
    {
        SyntaxNode? nearestFallback = null;
        int nearestDistance = int.MaxValue;

        foreach (SyntaxNode node in root.DescendantNodes())
        {
            switch (node)
            {
                case ThrowStatementSyntax ts when IsNotImplementedThrow(ts.Expression):
                    {
                        int distance = GetNodeLineDistance(ts, line);
                        if (distance == 0)
                            return ts;
                        if (distance <= LineDriftTolerance && distance < nearestDistance)
                        {
                            nearestDistance = distance;
                            nearestFallback = ts;
                        }
                        break;
                    }

                case ThrowExpressionSyntax te when IsNotImplementedThrow(te.Expression):
                    {
                        int distance = GetNodeLineDistance(te, line);
                        if (distance == 0)
                            return te;
                        if (distance <= LineDriftTolerance && distance < nearestDistance)
                        {
                            nearestDistance = distance;
                            nearestFallback = te;
                        }
                        break;
                    }

                case MethodDeclarationSyntax m when m.Body is { Statements.Count: 0 } &&
                                                    !m.Modifiers.Any(SyntaxKind.AbstractKeyword) &&
                                                    !m.Modifiers.Any(SyntaxKind.ExternKeyword):
                    {
                        int distance = GetTokenLineDistance(m.Identifier, line);
                        if (distance == 0)
                            return m;
                        if (distance <= LineDriftTolerance && distance < nearestDistance)
                        {
                            nearestDistance = distance;
                            nearestFallback = m;
                        }
                        break;
                    }

                case ConstructorDeclarationSyntax c when c.Body is { Statements.Count: 0 } &&
                                                         c.ParameterList.Parameters.Count > 0 &&
                                                         c.Initializer is null:
                    {
                        int distance = GetTokenLineDistance(c.Identifier, line);
                        if (distance == 0)
                            return c;
                        if (distance <= LineDriftTolerance && distance < nearestDistance)
                        {
                            nearestDistance = distance;
                            nearestFallback = c;
                        }
                        break;
                    }
            }
        }

        return nearestFallback;
    }

    private static int GetNodeLineDistance(SyntaxNode node, int line)
    {
        FileLinePositionSpan span = node.GetLocation().GetMappedLineSpan();
        int start = span.StartLinePosition.Line + 1;
        int end = span.EndLinePosition.Line + 1;
        if (line >= start && line <= end)
            return 0;
        return Math.Min(Math.Abs(start - line), Math.Abs(end - line));
    }

    private static int GetTokenLineDistance(SyntaxToken token, int line)
    {
        int start = token.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
        return Math.Abs(start - line);
    }

    private static bool IsNotImplementedThrow(ExpressionSyntax? expr) =>
        expr switch
        {
            ObjectCreationExpressionSyntax obj => GetSimpleTypeName(obj.Type) is "NotImplementedException",
            ImplicitObjectCreationExpressionSyntax => true,
            _ => false
        };

    private static string GetSimpleTypeName(TypeSyntax typeSyntax) =>
        typeSyntax switch
        {
            IdentifierNameSyntax id => id.Identifier.Text,
            QualifiedNameSyntax qn => qn.Right.Identifier.Text,
            AliasQualifiedNameSyntax aq => aq.Name.Identifier.Text,
            GenericNameSyntax gn => gn.Identifier.Text,
            _ => string.Empty
        };

    private static SyntaxNode? ReplaceThrowStatement(SyntaxNode root, ThrowStatementSyntax throwStmt, string newLine)
    {
        MethodDeclarationSyntax? method = throwStmt.FirstAncestorOrSelf<MethodDeclarationSyntax>();
        PropertyDeclarationSyntax? prop = throwStmt.FirstAncestorOrSelf<PropertyDeclarationSyntax>();
        AccessorDeclarationSyntax? accessor = throwStmt.FirstAncestorOrSelf<AccessorDeclarationSyntax>();
        LocalFunctionStatementSyntax? localFunc = throwStmt.FirstAncestorOrSelf<LocalFunctionStatementSyntax>();

        string indent = GetLeadingIndentation(throwStmt);

        if (accessor is not null &&
            (accessor.IsKind(SyntaxKind.SetAccessorDeclaration) || accessor.IsKind(SyntaxKind.InitAccessorDeclaration)))
        {
            StatementSyntax setterNoop = SyntaxFactory.ParseStatement($"{indent}return;{newLine}")
                .WithLeadingTrivia(SyntaxFactory.ParseLeadingTrivia($"{indent}// TODO: Implement setter logic{newLine}"));
            return root.ReplaceNode(throwStmt, setterNoop);
        }

        TypeSyntax? returnType = localFunc?.ReturnType ?? method?.ReturnType ?? prop?.Type;
        bool isAsync = localFunc?.Modifiers.Any(SyntaxKind.AsyncKeyword)
            ?? method?.Modifiers.Any(SyntaxKind.AsyncKeyword)
            ?? false;

        string returnTypeName = returnType?.ToString().Trim() ?? "void";
        if (IsVoidEquivalentReturn(returnTypeName, isAsync))
        {
            StatementSyntax noop = SyntaxFactory.ParseStatement($"{indent}return;{newLine}");
            return root.ReplaceNode(throwStmt, noop);
        }

        string memberName = localFunc?.Identifier.Text ?? method?.Identifier.Text ?? prop?.Identifier.Text ?? "Value";
        string exprText = SynthesizeDefaultExpression(returnTypeName, memberName, isAsync);
        StatementSyntax returnStmt = SyntaxFactory.ParseStatement($"{indent}return {exprText};{newLine}");
        return root.ReplaceNode(throwStmt, returnStmt);
    }

    private static SyntaxNode? ReplaceThrowExpression(SyntaxNode root, ThrowExpressionSyntax throwExpr, string newLine)
    {
        if (throwExpr.Parent is ArrowExpressionClauseSyntax arrowClause)
        {
            if (arrowClause.Parent is MethodDeclarationSyntax arrowMethod)
            {
                bool isAsync = arrowMethod.Modifiers.Any(SyntaxKind.AsyncKeyword);
                string returnTypeName = arrowMethod.ReturnType.ToString().Trim();

                if (returnTypeName is "void")
                {
                    string indent = GetLeadingIndentation(arrowMethod);
                    string bodyIndent = indent + "    ";
                    BlockSyntax blockBody = SyntaxFactory.Block(
                            SyntaxFactory.ParseStatement($"{bodyIndent}return;{newLine}"))
                        .WithOpenBraceToken(SyntaxFactory.Token(SyntaxKind.OpenBraceToken)
                            .WithLeadingTrivia(SyntaxFactory.ParseLeadingTrivia($"{newLine}{indent}"))
                            .WithTrailingTrivia(SyntaxFactory.EndOfLine(newLine)))
                        .WithCloseBraceToken(SyntaxFactory.Token(SyntaxKind.CloseBraceToken)
                            .WithLeadingTrivia(SyntaxFactory.ParseLeadingTrivia(indent))
                            .WithTrailingTrivia(SyntaxFactory.EndOfLine(newLine)));

                    MethodDeclarationSyntax updatedMethod = arrowMethod
                        .WithExpressionBody(null)
                        .WithSemicolonToken(default)
                        .WithBody(blockBody);

                    return root.ReplaceNode(arrowMethod, updatedMethod);
                }

                if (isAsync && returnTypeName is "Task" or "ValueTask")
                {
                    ExpressionSyntax awaitNoop = SyntaxFactory.ParseExpression("await Task.CompletedTask")
                        .WithTriviaFrom(throwExpr);
                    return root.ReplaceNode(throwExpr, awaitNoop);
                }
            }
            else if (arrowClause.Parent is AccessorDeclarationSyntax setterAccessor &&
                     (setterAccessor.IsKind(SyntaxKind.SetAccessorDeclaration) ||
                      setterAccessor.IsKind(SyntaxKind.InitAccessorDeclaration)))
            {
                string indent = GetLeadingIndentation(setterAccessor);
                string bodyIndent = indent + "    ";
                BlockSyntax blockBody = SyntaxFactory.Block(
                        SyntaxFactory.ParseStatement($"{bodyIndent}return;{newLine}"))
                    .WithOpenBraceToken(SyntaxFactory.Token(SyntaxKind.OpenBraceToken)
                        .WithLeadingTrivia(SyntaxFactory.ParseLeadingTrivia($"{newLine}{indent}"))
                        .WithTrailingTrivia(SyntaxFactory.EndOfLine(newLine)))
                    .WithCloseBraceToken(SyntaxFactory.Token(SyntaxKind.CloseBraceToken)
                        .WithLeadingTrivia(SyntaxFactory.ParseLeadingTrivia(indent))
                        .WithTrailingTrivia(SyntaxFactory.EndOfLine(newLine)));

                AccessorDeclarationSyntax updatedSetter = setterAccessor
                    .WithExpressionBody(null)
                    .WithSemicolonToken(default)
                    .WithBody(blockBody);

                return root.ReplaceNode(setterAccessor, updatedSetter);
            }
        }

        string exprText;
        if (throwExpr.FirstAncestorOrSelf<InterpolationSyntax>() is not null)
        {
            exprText = "string.Empty";
        }
        else
        {
            string? resolvedType = ResolveEnclosingExpressionType(throwExpr, out bool enclosingIsAsync);
            string memberName = GetEnclosingMemberName(throwExpr);
            exprText = SynthesizeDefaultExpression(resolvedType ?? "object", memberName, enclosingIsAsync);
        }

        ExpressionSyntax replacement = SyntaxFactory.ParseExpression(exprText)
            .WithTriviaFrom(throwExpr);

        return root.ReplaceNode(throwExpr, replacement);
    }

    private static string? ResolveEnclosingExpressionType(SyntaxNode node, out bool isAsync)
    {
        isAsync = false;

        SyntaxNode? current = node.Parent;
        while (current is not null)
        {
            if (current is InterpolationSyntax)
                return "string";

            if (current is AssignmentExpressionSyntax assign)
                return InferTypeFromIdentifierName(assign.Left.ToString());

            if (current is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax varDecl } })
            {
                string declaredType = varDecl.Type.ToString();
                if (!string.Equals(declaredType, "var", StringComparison.Ordinal))
                    return declaredType;
            }

            if (current is ArgumentSyntax arg && arg.Parent?.Parent is InvocationExpressionSyntax inv)
            {
                string invokedName = inv.Expression.ToString();
                string inferred = InferTypeFromIdentifierName(invokedName);
                if (inferred != "object")
                    return inferred;
            }

            if (current is ReturnStatementSyntax or ArrowExpressionClauseSyntax)
                break;

            if (current is SwitchExpressionArmSyntax or SwitchExpressionSyntax or ConditionalExpressionSyntax or ParenthesizedExpressionSyntax)
            {
                current = current.Parent;
                continue;
            }

            break;
        }

        for (SyntaxNode? ancestor = node.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            switch (ancestor)
            {
                case LocalFunctionStatementSyntax localFunc:
                    isAsync = localFunc.Modifiers.Any(SyntaxKind.AsyncKeyword);
                    return localFunc.ReturnType.ToString();

                case MethodDeclarationSyntax method:
                    isAsync = method.Modifiers.Any(SyntaxKind.AsyncKeyword);
                    string ret = method.ReturnType.ToString();
                    return ret is "void" ? InferTypeFromIdentifierName(method.Identifier.Text) : ret;

                case PropertyDeclarationSyntax prop:
                    return prop.Type.ToString();
            }
        }

        return null;
    }

    private static string InferTypeFromIdentifierName(string name)
    {
        if (name.Contains("text", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("tooltip", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("label", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("title", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("url", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("message", StringComparison.OrdinalIgnoreCase))
            return "string";
        if (name.Contains("color", StringComparison.OrdinalIgnoreCase))
            return "Color";
        if (name.Contains("brush", StringComparison.OrdinalIgnoreCase))
            return "Brush";
        if (name.Contains("count", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("index", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("priority", StringComparison.OrdinalIgnoreCase))
            return "int";
        if (name.StartsWith("is", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("has", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("can", StringComparison.OrdinalIgnoreCase))
            return "bool";
        return "object";
    }

    private static string GetEnclosingMemberName(SyntaxNode node)
    {
        for (SyntaxNode? current = node.Parent; current is not null; current = current.Parent)
        {
            switch (current)
            {
                case LocalFunctionStatementSyntax lf:
                    return lf.Identifier.Text;
                case MethodDeclarationSyntax m:
                    return m.Identifier.Text;
                case PropertyDeclarationSyntax p:
                    return p.Identifier.Text;
                case ConstructorDeclarationSyntax c:
                    return c.Identifier.Text;
            }
        }

        return "Value";
    }

    private static SyntaxNode? CompleteEmptyMethod(SyntaxNode root, MethodDeclarationSyntax method, string newLine)
    {
        if (method.Body is null)
            return null;

        string indent = GetLeadingIndentation(method) + "    ";
        string returnType = method.ReturnType.ToString().Trim();
        bool isAsync = method.Modifiers.Any(SyntaxKind.AsyncKeyword);

        List<StatementSyntax> statements = [];
        foreach (ParameterSyntax param in method.ParameterList.Parameters)
        {
            string pType = param.Type?.ToString().Trim() ?? string.Empty;
            string pName = param.Identifier.Text;
            if (string.IsNullOrEmpty(pType) || string.IsNullOrEmpty(pName))
                continue;

            if (param.Modifiers.Any(SyntaxKind.OutKeyword))
            {
                string outDefault = SynthesizeDefaultExpression(pType, pName);
                statements.Add(SyntaxFactory.ParseStatement($"{indent}{pName} = {outDefault};{newLine}"));
                continue;
            }

            if (param.Default is null && IsLikelyReferenceType(pType))
            {
                statements.Add(SyntaxFactory.ParseStatement($"{indent}ArgumentNullException.ThrowIfNull({pName});{newLine}"));
            }
        }

        if (!IsVoidEquivalentReturn(returnType, isAsync))
        {
            string exprText = SynthesizeDefaultExpression(returnType, method.Identifier.Text, isAsync);
            statements.Add(SyntaxFactory.ParseStatement($"{indent}return {exprText};{newLine}"));
        }
        else if (statements.Count == 0)
        {
            statements.Add(SyntaxFactory.ParseStatement($"{indent}return;{newLine}"));
        }

        BlockSyntax newBody = method.Body.WithStatements(SyntaxFactory.List(statements));
        return root.ReplaceNode(method.Body, newBody);
    }

    private static bool IsLikelyReferenceType(string rawTypeName)
    {
        string typeName = rawTypeName.Trim();
        if (typeName.Length == 0 || typeName.EndsWith('?') || typeName.StartsWith('('))
            return false;

        if (typeName.EndsWith("[]", StringComparison.Ordinal))
            return true;

        int genericIdx = typeName.IndexOf('<');
        string outerType = genericIdx > 0 ? typeName[..genericIdx].Trim() : typeName;
        int dotIdx = outerType.LastIndexOf('.');
        if (dotIdx >= 0)
            outerType = outerType[(dotIdx + 1)..];

        if (NonNullableValueTypes.Contains(outerType))
            return false;

        if (outerType is "string" or "object" or "dynamic")
            return true;

        // Avoid emitting ThrowIfNull for unconstrained generic type parameters (e.g., T, TKey, TValue)
        if (outerType.Length == 1 && char.IsUpper(outerType[0]))
            return false;
        if (outerType.Length >= 2 && outerType[0] == 'T' && char.IsUpper(outerType[1]))
            return false;

        return char.IsUpper(outerType[0]);
    }

    private static SyntaxNode? CompleteEmptyConstructor(SyntaxNode root, ConstructorDeclarationSyntax ctor, string newLine)
    {
        if (ctor.Body is null)
            return null;

        ClassDeclarationSyntax? cls = ctor.FirstAncestorOrSelf<ClassDeclarationSyntax>();
        if (cls is null)
            return null;

        Dictionary<string, string> assignmentTargets = new(StringComparer.OrdinalIgnoreCase);

        foreach (PropertyDeclarationSyntax prop in cls.Members.OfType<PropertyDeclarationSyntax>())
        {
            if (prop.AccessorList?.Accessors.Any(static a =>
                    a.IsKind(SyntaxKind.SetAccessorDeclaration) || a.IsKind(SyntaxKind.InitAccessorDeclaration)) == true)
            {
                string propName = prop.Identifier.Text;
                assignmentTargets.TryAdd(propName, propName);
            }
        }

        foreach (FieldDeclarationSyntax field in cls.Members.OfType<FieldDeclarationSyntax>())
        {
            if (field.Modifiers.Any(SyntaxKind.ConstKeyword) || field.Modifiers.Any(SyntaxKind.StaticKeyword))
                continue;

            foreach (VariableDeclaratorSyntax variable in field.Declaration.Variables)
            {
                string fieldName = variable.Identifier.Text;
                assignmentTargets[fieldName] = $"this.{fieldName}";
                if (fieldName.StartsWith('_') && fieldName.Length > 1)
                {
                    assignmentTargets[fieldName[1..]] = fieldName;
                }
            }
        }

        if (assignmentTargets.Count == 0)
            return null;

        string indent = GetLeadingIndentation(ctor) + "    ";
        List<StatementSyntax> assignments = [];

        foreach (ParameterSyntax param in ctor.ParameterList.Parameters)
        {
            string pName = param.Identifier.Text;
            string cleanKey = pName.TrimStart('@');
            if (assignmentTargets.TryGetValue(cleanKey, out string? target))
            {
                assignments.Add(SyntaxFactory.ParseStatement($"{indent}{target} = {pName};{newLine}"));
            }
        }

        if (assignments.Count == 0)
            return null;

        BlockSyntax newBody = ctor.Body.WithStatements(SyntaxFactory.List(assignments));
        return root.ReplaceNode(ctor.Body, newBody);
    }

    private static bool IsVoidEquivalentReturn(string typeName, bool isAsync) =>
        typeName is "void" || (isAsync && typeName is "Task" or "ValueTask");

    /// <summary><!-- scaffold -->Scaffold documentation for method SynthesizeDefaultExpression.</summary>
    /// <param name="rawTypeName"><!-- scaffold -->Scaffold documentation for string parameter rawTypeName.</param>
    /// <param name="memberName"><!-- scaffold -->Scaffold documentation for string parameter memberName.</param>
    /// <param name="isAsync"><!-- scaffold -->Scaffold documentation for bool parameter isAsync.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the string result.</returns>
    internal static string SynthesizeDefaultExpression(string rawTypeName, string memberName, bool isAsync = false)
    {
        string typeName = rawTypeName.Trim();

        if (typeName == "Task")
            return "Task.CompletedTask";

        if (typeName == "ValueTask")
            return "ValueTask.CompletedTask";

        if (TryUnwrapGenericTask(typeName, "Task<", out string innerTaskType))
        {
            string innerExpr = SynthesizeDefaultExpression(innerTaskType, memberName, isAsync: false);
            return isAsync ? innerExpr : $"Task.FromResult({innerExpr})";
        }

        if (TryUnwrapGenericTask(typeName, "ValueTask<", out string innerValueTaskType))
        {
            string innerExpr = SynthesizeDefaultExpression(innerValueTaskType, memberName, isAsync: false);
            return isAsync ? innerExpr : $"ValueTask.FromResult({innerExpr})";
        }

        if (typeName.EndsWith('?'))
            return "null";

        return typeName switch
        {
            "string" or "String" => $"\"{memberName}\"",
            "bool" or "Boolean" => memberName.StartsWith("Try", StringComparison.OrdinalIgnoreCase) ||
                                    memberName.StartsWith("Is", StringComparison.OrdinalIgnoreCase) ||
                                    memberName.StartsWith("Can", StringComparison.OrdinalIgnoreCase)
                                    ? "false" : "true",
            "int" or "Int32" or "long" or "Int64" or "short" or "Int16" or "byte" or "Byte"
                or "uint" or "UInt32" or "ulong" or "UInt64" or "ushort" or "UInt16" or "sbyte" or "SByte" => "0",
            "double" or "Double" => "0.0",
            "float" or "Single" => "0.0f",
            "decimal" or "Decimal" => "0m",
            "char" or "Char" => "'\\0'",
            "Guid" => "Guid.Empty",
            "DateTime" => "DateTime.UtcNow",
            "DateTimeOffset" => "DateTimeOffset.UtcNow",
            "TimeSpan" => "TimeSpan.Zero",
            "CancellationToken" => "CancellationToken.None",
            "Uri" => "new Uri(\"about:blank\")",
            "Version" => "new Version(1, 0)",
            "Color" => "Color.Empty",
            "Point" => "Point.Empty",
            "Size" => "Size.Empty",
            "Rectangle" => "Rectangle.Empty",
            _ when typeName.EndsWith("[]", StringComparison.Ordinal) => "[]",
            _ when typeName.StartsWith("FrozenSet<", StringComparison.Ordinal) => $"{typeName}.Empty",
            _ when typeName.StartsWith("List<", StringComparison.Ordinal) ||
                   typeName.StartsWith("IList<", StringComparison.Ordinal) ||
                   typeName.StartsWith("ICollection<", StringComparison.Ordinal) ||
                   typeName.StartsWith("IEnumerable<", StringComparison.Ordinal) ||
                   typeName.StartsWith("IReadOnlyList<", StringComparison.Ordinal) ||
                   typeName.StartsWith("IReadOnlyCollection<", StringComparison.Ordinal) ||
                   typeName.StartsWith("ImmutableArray<", StringComparison.Ordinal) ||
                   typeName.StartsWith("ReadOnlySpan<", StringComparison.Ordinal) ||
                   typeName.StartsWith("Span<", StringComparison.Ordinal) => "[]",
            _ when typeName.StartsWith("Dictionary<", StringComparison.Ordinal) ||
                   typeName.StartsWith("IDictionary<", StringComparison.Ordinal) ||
                   typeName.StartsWith("IReadOnlyDictionary<", StringComparison.Ordinal) => "[]",
            _ when typeName.StartsWith("HashSet<", StringComparison.Ordinal) ||
                   typeName.StartsWith("ISet<", StringComparison.Ordinal) => "[]",
            _ => "default!"
        };
    }

    private static bool TryUnwrapGenericTask(string typeName, string prefix, out string innerType)
    {
        if (typeName.StartsWith(prefix, StringComparison.Ordinal) && typeName.EndsWith('>'))
        {
            innerType = typeName[prefix.Length..^1].Trim();
            return !string.IsNullOrEmpty(innerType);
        }
        innerType = string.Empty;
        return false;
    }

    private static string GetLeadingIndentation(SyntaxNode node)
    {
        SyntaxTrivia ws = node.GetLeadingTrivia()
            .LastOrDefault(static t => t.IsKind(SyntaxKind.WhitespaceTrivia));
        return ws.ToString();
    }
}