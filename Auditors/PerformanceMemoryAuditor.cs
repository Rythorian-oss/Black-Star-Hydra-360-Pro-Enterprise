using BlackStarHydra360.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Frozen;

namespace BlackStarHydra360.Auditors;

/// <summary>
/// Deep single-pass Roslyn AST auditor specializing in:
/// - Performance & Hot-Path Bottlenecks (PERF001-PERF007: loop allocations, sync-over-async, Thread.Sleep in async, HttpClient exhaustion, unbounded Task.Run in loops)
/// - Data Collisions & Concurrency (CONC001-CONC002: mutable static collections, unsafe lock targets)
/// - Memory Allocations, LOH Pressure & Dispose Hygiene (MEM001-MEM005: LOH arrays >= 85KB, explicit GC.Collect, finalizer & IDisposable leaks)
/// </summary>
public static class PerformanceMemoryAuditor
{
    private const int LargeObjectHeapThresholdBytes = 85_000;

    private static readonly FrozenSet<string> MaterializingLinqMethods = new[]
    {
        "ToList",
        "ToArray",
        "ToDictionary",
        "ToHashSet",
        "ToLookup",
        "ToFrozenSet",
        "ToFrozenDictionary",
        "ToImmutableArray",
        "ToImmutableList",
        "ToImmutableDictionary",
        "ToImmutableHashSet"
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> MutableCollectionTypes = new[]
    {
        "List",
        "Dictionary",
        "HashSet",
        "Queue",
        "Stack",
        "LinkedList",
        "SortedDictionary",
        "SortedList",
        "SortedSet",
        "ObservableCollection",
        "Collection",
        "ArrayList",
        "Hashtable"
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> DisposableBaseTypes = new[]
    {
        "IDisposable",
        "AsyncDisposableBase",
        "Form",
        "Panel",
        "DataGridView",
        "UserControl",
        "Control",
        "Component",
        "Stream",
        "DbConnection",
        "HttpMessageHandler",
        "DelegatingHandler",
        "TextReader",
        "TextWriter",
        "WaitHandle",
        "SafeHandle"
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> DisposableFieldTypes = new[]
    {
        "SqlConnection",
        "SqliteConnection",
        "NpgsqlConnection",
        "DbConnection",
        "SqlCommand",
        "DbCommand",
        "SqlDataReader",
        "DbDataReader",
        "FileStream",
        "StreamReader",
        "StreamWriter",
        "BinaryReader",
        "BinaryWriter",
        "MemoryStream",
        "BufferedStream",
        "DeflateStream",
        "GZipStream",
        "BrotliStream",
        "CryptoStream",
        "NetworkStream",
        "NamedPipeClientStream",
        "NamedPipeServerStream",
        "HttpClient",
        "HttpResponseMessage",
        "HttpRequestMessage",
        "HttpMessageHandler",
        "SocketsHttpHandler",
        "HttpClientHandler",
        "Timer",
        "PeriodicTimer",
        "SemaphoreSlim",
        "ReaderWriterLockSlim",
        "CancellationTokenSource",
        "ManualResetEvent",
        "AutoResetEvent",
        "ManualResetEventSlim",
        "EventWaitHandle",
        "WaitHandle",
        "Mutex",
        "Socket",
        "TcpClient",
        "UdpClient",
        "Process",
        "SerialPort",
        "FileSystemWatcher",
        "ZipArchive",
        "MemoryMappedFile",
        "MemoryMappedViewAccessor",
        "SafeHandle",
        "X509Certificate2",
        "RSA",
        "Aes",
        "SHA256",
        "HashAlgorithm",
        "IncrementalHash",
        "Graphics",
        "Bitmap",
        "Pen",
        "SolidBrush",
        "Font"
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> KnownNumericTypes = new[]
    {
        "byte", "Byte", "sbyte", "SByte",
        "short", "Int16", "ushort", "UInt16",
        "int", "Int32", "uint", "UInt32",
        "long", "Int64", "ulong", "UInt64",
        "nint", "IntPtr", "nuint", "UIntPtr",
        "float", "Single", "double", "Double", "decimal", "Decimal"
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> TaskFactoryMethods = new[]
    {
        "Run",
        "FromResult",
        "WhenAll",
        "WhenAny",
        "StartNew"
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary><!-- scaffold -->Scaffold documentation for method AnalyzeSyntaxRoot.</summary>
    /// <param name="root"><!-- scaffold -->Scaffold documentation for SyntaxNode parameter root.</param>
    /// <param name="filePath"><!-- scaffold -->Scaffold documentation for string parameter filePath.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the List&lt;IssueModel&gt; result.</returns>
    public static List<IssueModel> AnalyzeSyntaxRoot(SyntaxNode root, string filePath)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        List<IssueModel> issues = [];
        AuditSyntaxWalker walker = new(filePath, issues);
        walker.Visit(root);
        return issues;
    }

    private sealed class AuditSyntaxWalker(string filePath, List<IssueModel> issues) : CSharpSyntaxWalker(SyntaxWalkerDepth.Node)
    {
        private readonly string _filePath = filePath;
        private readonly List<IssueModel> _issues = issues;
        private readonly Stack<bool> _asyncScopeStack = new();
        private int _loopDepth;

        private bool IsInsideLoop => _loopDepth > 0;
        private bool IsInsideAsyncCallable => _asyncScopeStack.Count > 0 && _asyncScopeStack.Peek();

        public override void VisitClassDeclaration(ClassDeclarationSyntax node)
        {
            CheckDisposeAndFinalizerHygiene(node);
            base.VisitClassDeclaration(node);
        }

        public override void VisitRecordDeclaration(RecordDeclarationSyntax node)
        {
            if (node.IsKind(SyntaxKind.RecordDeclaration))
            {
                CheckDisposeAndFinalizerHygiene(node);
            }
            base.VisitRecordDeclaration(node);
        }

        public override void VisitFieldDeclaration(FieldDeclarationSyntax node)
        {
            CheckMutableStaticField(node);
            base.VisitFieldDeclaration(node);
        }

        public override void VisitMethodDeclaration(MethodDeclarationSyntax node)
        {
            int savedLoopDepth = _loopDepth;
            _loopDepth = 0;
            _asyncScopeStack.Push(node.Modifiers.Any(SyntaxKind.AsyncKeyword));
            try
            {
                base.VisitMethodDeclaration(node);
            }
            finally
            {
                _asyncScopeStack.Pop();
                _loopDepth = savedLoopDepth;
            }
        }

        public override void VisitLocalFunctionStatement(LocalFunctionStatementSyntax node)
        {
            int savedLoopDepth = _loopDepth;
            _loopDepth = 0;
            _asyncScopeStack.Push(node.Modifiers.Any(SyntaxKind.AsyncKeyword));
            try
            {
                base.VisitLocalFunctionStatement(node);
            }
            finally
            {
                _asyncScopeStack.Pop();
                _loopDepth = savedLoopDepth;
            }
        }

        public override void VisitSimpleLambdaExpression(SimpleLambdaExpressionSyntax node)
        {
            int savedLoopDepth = _loopDepth;
            _loopDepth = 0;
            _asyncScopeStack.Push(node.Modifiers.Any(SyntaxKind.AsyncKeyword));
            try
            {
                base.VisitSimpleLambdaExpression(node);
            }
            finally
            {
                _asyncScopeStack.Pop();
                _loopDepth = savedLoopDepth;
            }
        }

        public override void VisitParenthesizedLambdaExpression(ParenthesizedLambdaExpressionSyntax node)
        {
            int savedLoopDepth = _loopDepth;
            _loopDepth = 0;
            _asyncScopeStack.Push(node.Modifiers.Any(SyntaxKind.AsyncKeyword));
            try
            {
                base.VisitParenthesizedLambdaExpression(node);
            }
            finally
            {
                _asyncScopeStack.Pop();
                _loopDepth = savedLoopDepth;
            }
        }

        public override void VisitAnonymousMethodExpression(AnonymousMethodExpressionSyntax node)
        {
            int savedLoopDepth = _loopDepth;
            _loopDepth = 0;
            _asyncScopeStack.Push(node.Modifiers.Any(SyntaxKind.AsyncKeyword));
            try
            {
                base.VisitAnonymousMethodExpression(node);
            }
            finally
            {
                _asyncScopeStack.Pop();
                _loopDepth = savedLoopDepth;
            }
        }

        public override void VisitConstructorDeclaration(ConstructorDeclarationSyntax node)
        {
            int savedLoopDepth = _loopDepth;
            _loopDepth = 0;
            _asyncScopeStack.Push(false);
            try
            {
                base.VisitConstructorDeclaration(node);
            }
            finally
            {
                _asyncScopeStack.Pop();
                _loopDepth = savedLoopDepth;
            }
        }

        public override void VisitDestructorDeclaration(DestructorDeclarationSyntax node)
        {
            int savedLoopDepth = _loopDepth;
            _loopDepth = 0;
            _asyncScopeStack.Push(false);
            try
            {
                base.VisitDestructorDeclaration(node);
            }
            finally
            {
                _asyncScopeStack.Pop();
                _loopDepth = savedLoopDepth;
            }
        }

        public override void VisitAccessorDeclaration(AccessorDeclarationSyntax node)
        {
            int savedLoopDepth = _loopDepth;
            _loopDepth = 0;
            _asyncScopeStack.Push(false);
            try
            {
                base.VisitAccessorDeclaration(node);
            }
            finally
            {
                _asyncScopeStack.Pop();
                _loopDepth = savedLoopDepth;
            }
        }

        public override void VisitForStatement(ForStatementSyntax node)
        {
            // Initializers run once before loop entry, not per iteration.
            if (node.Declaration is not null)
                Visit(node.Declaration);

            foreach (ExpressionSyntax initializer in node.Initializers)
                Visit(initializer);

            _loopDepth++;
            try
            {
                if (node.Condition is not null)
                    Visit(node.Condition);

                foreach (ExpressionSyntax incrementor in node.Incrementors)
                    Visit(incrementor);

                Visit(node.Statement);
            }
            finally
            {
                _loopDepth--;
            }
        }

        public override void VisitForEachStatement(ForEachStatementSyntax node)
        {
            // Collection expression is evaluated once prior to iteration.
            Visit(node.Expression);

            _loopDepth++;
            try
            {
                Visit(node.Statement);
            }
            finally
            {
                _loopDepth--;
            }
        }

        public override void VisitForEachVariableStatement(ForEachVariableStatementSyntax node)
        {
            Visit(node.Expression);

            _loopDepth++;
            try
            {
                Visit(node.Statement);
            }
            finally
            {
                _loopDepth--;
            }
        }

        public override void VisitWhileStatement(WhileStatementSyntax node)
        {
            _loopDepth++;
            try
            {
                Visit(node.Condition);
                Visit(node.Statement);
            }
            finally
            {
                _loopDepth--;
            }
        }

        public override void VisitDoStatement(DoStatementSyntax node)
        {
            _loopDepth++;
            try
            {
                Visit(node.Statement);
                Visit(node.Condition);
            }
            finally
            {
                _loopDepth--;
            }
        }

        public override void VisitAssignmentExpression(AssignmentExpressionSyntax node)
        {
            if (IsInsideLoop &&
                node.IsKind(SyntaxKind.AddAssignmentExpression) &&
                IsStringConcatenation(node))
            {
                AddIssue(_issues, node, _filePath, "PERF001", "Memory Allocation", IssueSeverity.Warning,
                    "String concatenation (+=) inside loop causes quadratic heap allocations.",
                    "Use StringBuilder or string.Create/Span<char> outside the loop.", true);
            }

            base.VisitAssignmentExpression(node);
        }

        public override void VisitInvocationExpression(InvocationExpressionSyntax node)
        {
            if (IsInsideLoop)
            {
                string? linqMethod = GetMemberInvocationName(node.Expression);
                if (linqMethod is not null && MaterializingLinqMethods.Contains(linqMethod))
                {
                    AddIssue(_issues, node, _filePath, "PERF002", "Memory Allocation", IssueSeverity.Warning,
                        $"LINQ '.{linqMethod}()' allocates a new heap collection on every loop iteration.",
                        "Iterate the IEnumerable directly or materialize once before the loop.", true);
                }

                if (node.Parent is ExpressionStatementSyntax &&
                    MatchesQualifiedStaticCall(node.Expression, "Task", "Run", "System.Threading.Tasks"))
                {
                    AddIssue(_issues, node, _filePath, "PERF007", "Performance Bottleneck", IssueSeverity.Warning,
                        "Fire-and-forget Task.Run() inside a loop floods the ThreadPool with unbounded work items.",
                        "Use Parallel.ForEachAsync with MaxDegreeOfParallelism or batch tasks via Task.WhenAll.", false);
                }
            }

            if (IsInsideAsyncCallable &&
                MatchesQualifiedStaticCall(node.Expression, "Thread", "Sleep", "System.Threading"))
            {
                AddIssue(_issues, node, _filePath, "PERF005", "Performance Bottleneck", IssueSeverity.Critical,
                    "Thread.Sleep() blocks a thread-pool thread inside an async method.",
                    "Replace Thread.Sleep(...) with await Task.Delay(...).", true);
            }

            if (MatchesQualifiedStaticCall(node.Expression, "GC", "Collect", "System"))
            {
                AddIssue(_issues, node, _filePath, "MEM002", "Memory Heap", IssueSeverity.Warning,
                    "Forced GC.Collect() suspends all threads and promotes short-lived objects to Gen 2.",
                    "Remove GC.Collect() and fix object lifetimes or use bounded caching.", true);
            }

            base.VisitInvocationExpression(node);
        }

        public override void VisitObjectCreationExpression(ObjectCreationExpressionSyntax node)
        {
            if (IsInsideLoop &&
                MatchesTypeName(node.Type, "Regex", "System.Text.RegularExpressions"))
            {
                AddIssue(_issues, node, _filePath, "PERF003", "Performance Bottleneck", IssueSeverity.Critical,
                    "new Regex() instantiated inside a loop — recompiles state machine on every iteration.",
                    "Hoist Regex to a static readonly field, [GeneratedRegex], or AuditCacheManager.GetOrAddRegex().", true);
            }

            if (MatchesTypeName(node.Type, "HttpClient", "System.Net.Http") &&
                !IsApprovedSingletonHttpClientCreation(node))
            {
                AddIssue(_issues, node, _filePath, "PERF006", "Resource Exhaustion", IssueSeverity.Critical,
                    "Short-lived HttpClient instance causes socket exhaustion under load.",
                    "Reuse a static/singleton HttpClient or inject IHttpClientFactory.", false);
            }

            base.VisitObjectCreationExpression(node);
        }

        public override void VisitImplicitObjectCreationExpression(ImplicitObjectCreationExpressionSyntax node)
        {
            TypeSyntax? targetType = ResolveImplicitCreationTargetType(node);
            if (targetType is not null)
            {
                if (IsInsideLoop &&
                    MatchesTypeName(targetType, "Regex", "System.Text.RegularExpressions"))
                {
                    AddIssue(_issues, node, _filePath, "PERF003", "Performance Bottleneck", IssueSeverity.Critical,
                        "Regex instantiated inside a loop — recompiles state machine on every iteration.",
                        "Hoist Regex to a static readonly field, [GeneratedRegex], or AuditCacheManager.GetOrAddRegex().", true);
                }

                if (MatchesTypeName(targetType, "HttpClient", "System.Net.Http") &&
                    !IsApprovedSingletonHttpClientCreation(node))
                {
                    AddIssue(_issues, node, _filePath, "PERF006", "Resource Exhaustion", IssueSeverity.Critical,
                        "Short-lived HttpClient instance causes socket exhaustion under load.",
                        "Reuse a static/singleton HttpClient or inject IHttpClientFactory.", false);
                }
            }

            base.VisitImplicitObjectCreationExpression(node);
        }

        public override void VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
        {
            string name = node.Name.Identifier.Text;
            if (name is "GetResult" &&
                node.Parent is InvocationExpressionSyntax &&
                node.Expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "GetAwaiter" } })
            {
                AddIssue(_issues, node, _filePath, "PERF004", "Performance Bottleneck", IssueSeverity.Critical,
                    "Blocking sync-over-async call 'GetAwaiter().GetResult()' risks thread-pool starvation and UI deadlocks.",
                    "Use 'await' asynchronously instead of blocking.", false);
            }
            else if (name is "Wait" &&
                     node.Parent is InvocationExpressionSyntax &&
                     IsLikelyTaskExpression(node.Expression))
            {
                AddIssue(_issues, node, _filePath, "PERF004", "Performance Bottleneck", IssueSeverity.Critical,
                    "Blocking sync-over-async call 'Wait()' risks thread-pool starvation and UI deadlocks.",
                    "Use 'await' asynchronously instead of blocking.", false);
            }
            else if (name is "Result" &&
                     IsLikelyTaskExpression(node.Expression))
            {
                AddIssue(_issues, node, _filePath, "PERF004", "Performance Bottleneck", IssueSeverity.Critical,
                    "Blocking sync-over-async call '.Result' risks thread-pool starvation and UI deadlocks.",
                    "Use 'await' asynchronously instead of blocking.", false);
            }

            base.VisitMemberAccessExpression(node);
        }

        public override void VisitLockStatement(LockStatementSyntax node)
        {
            ExpressionSyntax expr = node.Expression;
            bool isUnsafeTarget = expr is ThisExpressionSyntax or BaseExpressionSyntax or TypeOfExpressionSyntax or LiteralExpressionSyntax ||
                (expr is InvocationExpressionSyntax inv &&
                 GetMemberInvocationName(inv.Expression) is "GetType");

            if (isUnsafeTarget)
            {
                AddIssue(_issues, node, _filePath, "CONC002", "Data Collision", IssueSeverity.Critical,
                    $"Locking on '{expr}' exposes the lock publicly, locks on boxed value types, or interns strings across the AppDomain, causing deadlocks.",
                    "Lock on a private readonly object (or System.Threading.Lock in .NET 9+).", false);
            }

            base.VisitLockStatement(node);
        }

        public override void VisitArrayCreationExpression(ArrayCreationExpressionSyntax node)
        {
            if (node.Parent is not StackAllocArrayCreationExpressionSyntax)
            {
                int elementBytes = GetElementByteSize(node.Type.ElementType);
                ExpressionSyntax? rankSize = node.Type.RankSpecifiers.FirstOrDefault()?.Sizes.FirstOrDefault();
                if (rankSize is LiteralExpressionSyntax { Token.Value: int count } &&
                    count > 0 &&
                    (long)count * elementBytes >= LargeObjectHeapThresholdBytes)
                {
                    long totalBytes = (long)count * elementBytes;
                    AddIssue(_issues, node, _filePath, "MEM001", "Memory Heap (LOH)", IssueSeverity.Warning,
                        $"new {node.Type.ElementType}[{count}] (~{totalBytes:N0} bytes) allocates directly on the Large Object Heap (LOH >= 85KB), causing GC fragmentation.",
                        $"Rent buffers from ArrayPool<{node.Type.ElementType}>.Shared instead of allocating large arrays.", false);
                }
            }

            base.VisitArrayCreationExpression(node);
        }

        private void CheckMutableStaticField(FieldDeclarationSyntax field)
        {
            if (!field.Modifiers.Any(SyntaxKind.StaticKeyword))
                return;

            string baseType = GetSimpleTypeName(field.Declaration.Type);
            if (MutableCollectionTypes.Contains(baseType))
            {
                AddIssue(_issues, field, _filePath, "CONC001", "Data Collision", IssueSeverity.Critical,
                    $"Static mutable '{field.Declaration.Type}' is not thread-safe and causes data collisions under concurrent access.",
                    "Use FrozenSet/FrozenDictionary, ConcurrentDictionary, ImmutableArray, or guard all access with a dedicated Lock.", true);
                return;
            }

            // Also detect interface-typed static fields initialized with mutable collections (e.g., static IList<T> _x = new List<T>())
            foreach (VariableDeclaratorSyntax variable in field.Declaration.Variables)
            {
                if (variable.Initializer?.Value is ObjectCreationExpressionSyntax creation)
                {
                    string createdBaseType = GetSimpleTypeName(creation.Type);
                    if (MutableCollectionTypes.Contains(createdBaseType))
                    {
                        AddIssue(_issues, field, _filePath, "CONC001", "Data Collision", IssueSeverity.Critical,
                            $"Static field '{variable.Identifier.Text}' is initialized with mutable '{creation.Type}', risking data collisions under concurrent access.",
                            "Use FrozenSet/FrozenDictionary, ConcurrentDictionary, ImmutableArray, or guard all access with a dedicated Lock.", true);
                        return;
                    }
                }
            }
        }

        private void CheckDisposeAndFinalizerHygiene(TypeDeclarationSyntax typeDecl)
        {
            if (typeDecl.Modifiers.Any(SyntaxKind.PartialKeyword))
                return;

            bool implementsDisposable = false;
            bool implementsAsyncDisposable = false;
            if (typeDecl.BaseList is not null)
            {
                foreach (BaseTypeSyntax baseType in typeDecl.BaseList.Types)
                {
                    string simpleName = GetSimpleTypeName(baseType.Type);
                    if (simpleName.Equals("IAsyncDisposable", StringComparison.Ordinal))
                    {
                        implementsAsyncDisposable = true;
                    }
                    else if (DisposableBaseTypes.Contains(simpleName))
                    {
                        implementsDisposable = true;
                        break;
                    }
                }
            }

            DestructorDeclarationSyntax? finalizer = null;
            MethodDeclarationSyntax? disposeMethod = null;

            foreach (MemberDeclarationSyntax member in typeDecl.Members)
            {
                if (member is DestructorDeclarationSyntax dtor)
                {
                    finalizer = dtor;
                }
                else if (member is MethodDeclarationSyntax method &&
                         method.Identifier.Text is "Dispose" &&
                         method.ParameterList.Parameters.Count is 0)
                {
                    disposeMethod = method;
                }
            }

            // MEM003: Finalizer (~Class) defined without IDisposable + GC.SuppressFinalize
            if (finalizer is not null && !implementsDisposable)
            {
                AddIssue(_issues, finalizer, _filePath, "MEM003", "GC Finalizer", IssueSeverity.Critical,
                    $"Type '{typeDecl.Identifier.Text}' defines a finalizer (~{typeDecl.Identifier.Text}) without implementing IDisposable.",
                    "Implement IDisposable and call GC.SuppressFinalize(this) in Dispose() so objects don't linger in the finalizer queue.", false);
            }

            // MEM004: Type owns IDisposable fields (SqlConnection, FileStream, SemaphoreSlim, etc.) without implementing IDisposable
            if (!implementsDisposable && !implementsAsyncDisposable)
            {
                foreach (FieldDeclarationSyntax field in typeDecl.Members.OfType<FieldDeclarationSyntax>())
                {
                    if (field.Modifiers.Any(SyntaxKind.StaticKeyword))
                        continue;

                    string fieldType = GetSimpleTypeName(field.Declaration.Type);
                    if (DisposableFieldTypes.Contains(fieldType))
                    {
                        string fieldNames = string.Join(", ", field.Declaration.Variables.Select(static v => v.Identifier.Text));
                        AddIssue(_issues, field, _filePath, "MEM004", "Dispose Leak", IssueSeverity.Critical,
                            $"Type '{typeDecl.Identifier.Text}' owns IDisposable field '{fieldNames}' ({fieldType}) but does not implement IDisposable.",
                            "Implement IDisposable on the type and dispose owned resources deterministically.", true);
                    }
                }
            }

            // MEM005: Dispose() exists on unsealed type or type with finalizer without GC.SuppressFinalize(this)
            if (implementsDisposable &&
                disposeMethod is not null &&
                (finalizer is not null || !typeDecl.Modifiers.Any(SyntaxKind.SealedKeyword)) &&
                !CallsSuppressFinalize(disposeMethod))
            {
                AddIssue(_issues, disposeMethod, _filePath, "MEM005", "GC Finalizer", IssueSeverity.Warning,
                    $"'{typeDecl.Identifier.Text}.Dispose()' does not call GC.SuppressFinalize(this).",
                    "Add GC.SuppressFinalize(this); at the end of Dispose() to prevent unnecessary finalizer overhead.", true);
            }
        }
    }

    /// <summary>
    /// Accurately distinguishes true string concatenation (+=) from numeric accumulation
    /// (e.g., dot-product `result += left[i] * right[i]` or counter increments).
    /// </summary>
    private static bool IsStringConcatenation(AssignmentExpressionSyntax assign)
    {
        if (assign.Right is BinaryExpressionSyntax bin)
        {
            SyntaxKind kind = bin.Kind();
            if (kind is SyntaxKind.MultiplyExpression or
                SyntaxKind.DivideExpression or
                SyntaxKind.SubtractExpression or
                SyntaxKind.ModuloExpression or
                SyntaxKind.LeftShiftExpression or
                SyntaxKind.RightShiftExpression or
                SyntaxKind.BitwiseAndExpression or
                SyntaxKind.BitwiseOrExpression or
                SyntaxKind.ExclusiveOrExpression)
            {
                return false;
            }

            if (kind is SyntaxKind.AddExpression &&
                (ContainsStringLiteralOrInterpolation(bin.Left) || ContainsStringLiteralOrInterpolation(bin.Right)))
            {
                return true;
            }
        }

        if (assign.Right is LiteralExpressionSyntax lit)
        {
            if (lit.IsKind(SyntaxKind.StringLiteralExpression) ||
                lit.IsKind(SyntaxKind.CharacterLiteralExpression) ||
                lit.IsKind(SyntaxKind.Utf8StringLiteralExpression))
            {
                return true;
            }

            if (lit.IsKind(SyntaxKind.NumericLiteralExpression))
                return false;
        }

        if (assign.Right is InterpolatedStringExpressionSyntax)
            return true;

        if (assign.Left is IdentifierNameSyntax { Identifier.Text: var targetName })
        {
            if (TryResolveDeclaredTypeName(assign, targetName, out string? declaredType) && declaredType is not null)
            {
                if (declaredType is "string" or "String")
                    return true;
                if (KnownNumericTypes.Contains(declaredType))
                    return false;
            }
        }
        else if (assign.Left is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name.Identifier.Text: var memberName })
        {
            TypeDeclarationSyntax? enclosingType = assign.FirstAncestorOrSelf<TypeDeclarationSyntax>();
            if (enclosingType is not null &&
                TryResolveMemberTypeName(enclosingType, memberName, out string? memberType) &&
                memberType is not null)
            {
                if (memberType is "string" or "String")
                    return true;
                if (KnownNumericTypes.Contains(memberType))
                    return false;
            }
        }

        return false;
    }

    private static bool ContainsStringLiteralOrInterpolation(ExpressionSyntax expr) =>
        expr switch
        {
            InterpolatedStringExpressionSyntax => true,
            LiteralExpressionSyntax lit => lit.IsKind(SyntaxKind.StringLiteralExpression) ||
                                           lit.IsKind(SyntaxKind.CharacterLiteralExpression) ||
                                           lit.IsKind(SyntaxKind.Utf8StringLiteralExpression),
            BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } add =>
                ContainsStringLiteralOrInterpolation(add.Left) || ContainsStringLiteralOrInterpolation(add.Right),
            ParenthesizedExpressionSyntax paren => ContainsStringLiteralOrInterpolation(paren.Expression),
            _ => false
        };

    private static bool TryResolveDeclaredTypeName(SyntaxNode contextNode, string identifierName, out string? simpleTypeName)
    {
        for (SyntaxNode? current = contextNode.Parent; current is not null; current = current.Parent)
        {
            switch (current)
            {
                case BaseMethodDeclarationSyntax method:
                    foreach (ParameterSyntax param in method.ParameterList.Parameters)
                    {
                        if (param.Identifier.Text == identifierName && param.Type is not null)
                        {
                            simpleTypeName = GetSimpleTypeName(param.Type);
                            return true;
                        }
                    }

                    foreach (VariableDeclarationSyntax vd in method.DescendantNodes().OfType<VariableDeclarationSyntax>())
                    {
                        foreach (VariableDeclaratorSyntax v in vd.Variables)
                        {
                            if (v.Identifier.Text == identifierName)
                            {
                                simpleTypeName = GetSimpleTypeName(vd.Type);
                                return true;
                            }
                        }
                    }
                    break;

                case TypeDeclarationSyntax typeDecl:
                    if (TryResolveMemberTypeName(typeDecl, identifierName, out simpleTypeName))
                        return true;
                    break;
            }
        }

        simpleTypeName = null;
        return false;
    }

    private static bool TryResolveMemberTypeName(TypeDeclarationSyntax typeDecl, string memberName, out string? simpleTypeName)
    {
        foreach (MemberDeclarationSyntax member in typeDecl.Members)
        {
            switch (member)
            {
                case FieldDeclarationSyntax field:
                    foreach (VariableDeclaratorSyntax v in field.Declaration.Variables)
                    {
                        if (v.Identifier.Text == memberName)
                        {
                            simpleTypeName = GetSimpleTypeName(field.Declaration.Type);
                            return true;
                        }
                    }
                    break;

                case PropertyDeclarationSyntax prop when prop.Identifier.Text == memberName:
                    simpleTypeName = GetSimpleTypeName(prop.Type);
                    return true;
            }
        }

        simpleTypeName = null;
        return false;
    }

    private static bool IsApprovedSingletonHttpClientCreation(ExpressionSyntax creation)
    {
        for (SyntaxNode? current = creation.Parent; current is not null; current = current.Parent)
        {
            switch (current)
            {
                case FieldDeclarationSyntax field:
                    return field.Modifiers.Any(SyntaxKind.StaticKeyword);

                case PropertyDeclarationSyntax prop:
                    return prop.Modifiers.Any(SyntaxKind.StaticKeyword);

                case ConstructorDeclarationSyntax ctor:
                    return ctor.Modifiers.Any(SyntaxKind.StaticKeyword);

                case MethodDeclarationSyntax method:
                    return method.Modifiers.Any(SyntaxKind.StaticKeyword) &&
                           MatchesTypeName(method.ReturnType, "HttpClient", "System.Net.Http");

                case LocalFunctionStatementSyntax:
                case AnonymousFunctionExpressionSyntax:
                case AccessorDeclarationSyntax:
                    return false;
            }
        }

        return false;
    }

    private static TypeSyntax? ResolveImplicitCreationTargetType(ImplicitObjectCreationExpressionSyntax creation) =>
        creation.Parent switch
        {
            EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax varDecl } }
                when !varDecl.Type.IsVar => varDecl.Type,
            EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax propDecl } => propDecl.Type,
            _ => null
        };

    private static bool IsLikelyTaskExpression(ExpressionSyntax expr)
    {
        while (true)
        {
            if (expr is ParenthesizedExpressionSyntax paren)
            {
                expr = paren.Expression;
                continue;
            }

            if (expr is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "ConfigureAwait" } cfgAccess })
            {
                expr = cfgAccess.Expression;
                continue;
            }

            break;
        }

        if (expr is InvocationExpressionSyntax inv)
        {
            string? methodName = GetMemberInvocationName(inv.Expression);
            if (methodName is not null)
            {
                if (methodName.EndsWith("Async", StringComparison.Ordinal))
                    return true;

                if (TaskFactoryMethods.Contains(methodName) &&
                    inv.Expression is MemberAccessExpressionSyntax ma &&
                    GetSimpleExpressionName(ma.Expression) is "Task" or "ValueTask" or "Factory")
                {
                    return true;
                }
            }

            return false;
        }

        string? receiverName = GetSimpleExpressionName(expr);
        return receiverName is not null &&
               !string.Equals(receiverName, "Task", StringComparison.Ordinal) &&
               !string.Equals(receiverName, "ValueTask", StringComparison.Ordinal) &&
               receiverName.Contains("Task", StringComparison.OrdinalIgnoreCase);
    }

    private static bool CallsSuppressFinalize(MethodDeclarationSyntax disposeMethod)
    {
        foreach (InvocationExpressionSyntax invoke in disposeMethod.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (MatchesQualifiedStaticCall(invoke.Expression, "GC", "SuppressFinalize", "System"))
                return true;
        }
        return false;
    }

    private static int GetElementByteSize(TypeSyntax elementType)
    {
        string simpleName = GetSimpleTypeName(elementType);
        return simpleName switch
        {
            "byte" or "Byte" or "sbyte" or "SByte" or "bool" or "Boolean" => 1,
            "short" or "Int16" or "ushort" or "UInt16" or "char" or "Char" => 2,
            "int" or "Int32" or "uint" or "UInt32" or "float" or "Single" => 4,
            "long" or "Int64" or "ulong" or "UInt64" or "double" or "Double" or "nint" or "IntPtr" or "nuint" or "UIntPtr" => 8,
            "decimal" or "Decimal" or "Guid" => 16,
            _ => 8
        };
    }

    private static string GetSimpleTypeName(TypeSyntax? typeSyntax)
    {
        while (typeSyntax is NullableTypeSyntax nullable)
            typeSyntax = nullable.ElementType;

        return typeSyntax switch
        {
            IdentifierNameSyntax id => id.Identifier.Text,
            PredefinedTypeSyntax pre => pre.Keyword.Text,
            QualifiedNameSyntax qn => qn.Right.Identifier.Text,
            AliasQualifiedNameSyntax aq => aq.Name.Identifier.Text,
            GenericNameSyntax gn => gn.Identifier.Text,
            _ => string.Empty
        };
    }

    private static string? GetSimpleExpressionName(ExpressionSyntax? expression) =>
        expression switch
        {
            IdentifierNameSyntax id => id.Identifier.Text,
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.Text,
            AliasQualifiedNameSyntax aq => aq.Name.Identifier.Text,
            GenericNameSyntax gn => gn.Identifier.Text,
            _ => null
        };

    private static string? GetMemberInvocationName(ExpressionSyntax? expression) =>
        expression switch
        {
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.Text,
            MemberBindingExpressionSyntax mb => mb.Name.Identifier.Text,
            IdentifierNameSyntax id => id.Identifier.Text,
            _ => null
        };

    private static bool MatchesQualifiedStaticCall(
        ExpressionSyntax? expression,
        string expectedType,
        string expectedMember,
        string expectedNamespace)
    {
        if (expression is not MemberAccessExpressionSyntax ma ||
            !string.Equals(ma.Name.Identifier.Text, expectedMember, StringComparison.Ordinal))
        {
            return false;
        }

        return ma.Expression switch
        {
            IdentifierNameSyntax id => string.Equals(id.Identifier.Text, expectedType, StringComparison.Ordinal),
            AliasQualifiedNameSyntax aq => string.Equals(aq.Name.Identifier.Text, expectedType, StringComparison.Ordinal),
            MemberAccessExpressionSyntax outer when string.Equals(outer.Name.Identifier.Text, expectedType, StringComparison.Ordinal) =>
                MatchesNamespaceChain(outer.Expression, expectedNamespace),
            _ => false
        };
    }

    private static bool MatchesTypeName(TypeSyntax? typeSyntax, string expectedType, string expectedNamespace)
    {
        while (typeSyntax is NullableTypeSyntax nullable)
            typeSyntax = nullable.ElementType;

        return typeSyntax switch
        {
            IdentifierNameSyntax id => string.Equals(id.Identifier.Text, expectedType, StringComparison.Ordinal),
            AliasQualifiedNameSyntax aq => string.Equals(aq.Name.Identifier.Text, expectedType, StringComparison.Ordinal),
            QualifiedNameSyntax qn when string.Equals(qn.Right.Identifier.Text, expectedType, StringComparison.Ordinal) =>
                MatchesNamespaceChain(qn.Left, expectedNamespace),
            _ => false
        };
    }

    private static bool MatchesNamespaceChain(ExpressionSyntax expr, string expectedNamespace)
    {
        string normalized = expr switch
        {
            AliasQualifiedNameSyntax { Alias.Identifier.Text: "global", Name: var name } => name.ToString(),
            _ => expr.ToString()
        };

        return string.Equals(normalized, expectedNamespace, StringComparison.Ordinal);
    }

    private static void AddIssue(
        List<IssueModel> issues,
        SyntaxNode node,
        string filePath,
        string ruleId,
        string category,
        IssueSeverity severity,
        string description,
        string suggestedFix,
        bool isFixable)
    {
        FileLinePositionSpan span = node.GetLocation().GetLineSpan();
        issues.Add(new IssueModel
        {
            RuleId = ruleId,
            FilePath = filePath,
            LineNumber = span.StartLinePosition.Line + 1,
            Column = span.StartLinePosition.Character + 1,
            Category = category,
            Description = description,
            Severity = severity,
            CodeSnippet = node.ToString().Trim().Truncate(90),
            SuggestedFix = suggestedFix,
            IsFixable = isFixable,
            IssueType = "Roslyn-PerfMem"
        });
    }
}