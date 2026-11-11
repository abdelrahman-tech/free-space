using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace FreeSpace.TestKit;

/// <summary>Discovers and runs <see cref="FactAttribute"/>/<see cref="TheoryAttribute"/> tests in an assembly.</summary>
public static class TestRunner
{
    private static readonly TimeSpan DefaultTestTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Runs all tests. Arguments: <c>--filter text</c> (substring of "Class.Method"), <c>--list</c>,
    /// <c>--tsv path</c>, <c>--timeout seconds</c>, <c>--quiet</c> (only failures).
    /// </summary>
    /// <returns>0 when every executed test passed, otherwise 1.</returns>
    public static Task<int> RunAsync(Assembly assembly, string[] args)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return RunAsync(assembly.GetTypes().Where(candidateType => candidateType is { IsClass: true, IsAbstract: false, IsPublic: true }), args);
    }

    internal static async Task<int> RunAsync(IEnumerable<Type> types, string[] args)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(args);

        RunOptions options = RunOptions.Parse(args);
        List<TestCase> cases = Discover(types)
            .Where(testCase => options.Filter is null
                               || testCase.DisplayName.Contains(options.Filter, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (options.ListOnly)
        {
            foreach (TestCase testCase in cases) Console.WriteLine(testCase.DisplayName);
            Console.WriteLine($"{cases.Count} test case(s).");
            return 0;
        }

        List<TestResult> results = [];
        Stopwatch total = Stopwatch.StartNew();

        foreach (IGrouping<Type, TestCase> classGroup in cases.GroupBy(testCase => testCase.ClassType))
        {
            ClassFixtures fixtures = new(classGroup.Key);
            try
            {
                foreach (TestCase testCase in classGroup)
                {
                    TestResult result = await ExecuteAsync(testCase, fixtures, options.Timeout).ConfigureAwait(false);
                    results.Add(result);
                    Report(result, options.Quiet);
                }
            }
            finally
            {
                await fixtures.DisposeAsync().ConfigureAwait(false);
            }
        }

        total.Stop();
        int passed = results.Count(result => result.Status == TestStatus.Passed);
        int failed = results.Count(result => result.Status == TestStatus.Failed);
        int skipped = results.Count(result => result.Status == TestStatus.Skipped);
        Console.WriteLine();
        Console.WriteLine($"Total: {results.Count}  Passed: {passed}  Failed: {failed}  Skipped: {skipped}  Time: {total.Elapsed.TotalSeconds:F1}s");

        if (options.TsvPath is not null) WriteTsv(options.TsvPath, results);
        return failed == 0 && results.Count > 0 ? 0 : 1;
    }

    internal static IEnumerable<TestCase> Discover(IEnumerable<Type> types)
    {
        foreach (Type type in types.OrderBy(candidateType => candidateType.FullName, StringComparer.Ordinal))
        {
            foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                         .OrderBy(candidateMethod => candidateMethod.MetadataToken))
            {
                FactAttribute? fact = method.GetCustomAttribute<FactAttribute>();
                if (fact is null) continue;

                if (fact is not TheoryAttribute)
                {
                    yield return new TestCase(type, method, [], fact.Skip);
                    continue;
                }

                List<object?[]> rows = [];
                rows.AddRange(method.GetCustomAttributes<InlineDataAttribute>().Select(row => row.Data));
                foreach (MemberDataAttribute memberData in method.GetCustomAttributes<MemberDataAttribute>())
                    rows.AddRange(ReadMemberData(type, memberData.MemberName));

                if (rows.Count == 0)
                    yield return new TestCase(type, method, [], "Theory has no data rows.");
                foreach (object?[] row in rows)
                    yield return new TestCase(type, method, row, fact.Skip);
            }
        }
    }

    private static IEnumerable<object?[]> ReadMemberData(Type type, string memberName)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        object? value = type.GetProperty(memberName, flags)?.GetValue(null)
                        ?? type.GetMethod(memberName, flags, Type.EmptyTypes)?.Invoke(null, null)
                        ?? type.GetField(memberName, flags)?.GetValue(null);
        if (value is not IEnumerable<object?[]> rows)
            throw new InvalidOperationException($"MemberData '{memberName}' on {type.Name} must return IEnumerable<object?[]>.");
        return rows;
    }

    private static async Task<TestResult> ExecuteAsync(TestCase testCase, ClassFixtures fixtures, TimeSpan timeout)
    {
        if (testCase.SkipReason is not null)
            return new TestResult(testCase, TestStatus.Skipped, TimeSpan.Zero, testCase.SkipReason);

        Stopwatch stopwatch = Stopwatch.StartNew();
        try
        {
            Task run = Task.Run(() => InvokeAsync(testCase, fixtures));
            Task finished = await Task.WhenAny(run, Task.Delay(timeout)).ConfigureAwait(false);
            if (finished != run)
                return new TestResult(testCase, TestStatus.Failed, stopwatch.Elapsed, $"Timed out after {timeout.TotalSeconds:0.##}s.");
            await run.ConfigureAwait(false);
            return new TestResult(testCase, TestStatus.Passed, stopwatch.Elapsed, null);
        }
        catch (Exception ex)
        {
            return new TestResult(testCase, TestStatus.Failed, stopwatch.Elapsed, Describe(ex));
        }
    }

    private static async Task InvokeAsync(TestCase testCase, ClassFixtures fixtures)
    {
        object instance = await fixtures.CreateInstanceAsync().ConfigureAwait(false);
        try
        {
            if (instance is IAsyncLifetime lifetime) await lifetime.InitializeAsync().ConfigureAwait(false);
            object?[] arguments = ConvertArguments(testCase.Method, testCase.Arguments);
            object? returned;
            try
            {
                returned = testCase.Method.Invoke(instance, arguments);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }

            switch (returned)
            {
                case Task task: await task.ConfigureAwait(false); break;
                case ValueTask valueTask: await valueTask.ConfigureAwait(false); break;
            }
        }
        finally
        {
            if (instance is IAsyncLifetime lifetime) await lifetime.DisposeAsync().ConfigureAwait(false);
            if (instance is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            else if (instance is IDisposable disposable) disposable.Dispose();
        }
    }

    internal static object?[] ConvertArguments(MethodInfo method, object?[] supplied)
    {
        ParameterInfo[] parameters = method.GetParameters();
        if (parameters.Length != supplied.Length)
            throw new InvalidOperationException($"{method.Name} expects {parameters.Length} argument(s) but the data row has {supplied.Length}.");

        object?[] converted = new object?[supplied.Length];
        for (int index = 0; index < supplied.Length; index++)
            converted[index] = ConvertValue(supplied[index], parameters[index].ParameterType);
        return converted;
    }

    private static object? ConvertValue(object? value, Type targetType)
    {
        Type underlying = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (value is null) return underlying.IsValueType && Nullable.GetUnderlyingType(targetType) is null ? Activator.CreateInstance(underlying) : null;
        if (underlying.IsInstanceOfType(value)) return value;
        if (underlying.IsEnum) return value is string name ? Enum.Parse(underlying, name, ignoreCase: true) : Enum.ToObject(underlying, value);
        if (underlying == typeof(Guid) && value is string guidText) return Guid.Parse(guidText);
        if (underlying == typeof(DateTimeOffset) && value is string offsetText) return DateTimeOffset.Parse(offsetText, CultureInfo.InvariantCulture);
        if (underlying == typeof(DateOnly) && value is string dateText) return DateOnly.Parse(dateText, CultureInfo.InvariantCulture);
        if (underlying == typeof(TimeOnly) && value is string timeText) return TimeOnly.Parse(timeText, CultureInfo.InvariantCulture);
        return Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture);
    }

    private static string Describe(Exception ex)
    {
        StringBuilder text = new();
        text.Append(ex is AssertionException ? ex.Message : $"{ex.GetType().FullName}: {ex.Message}");
        if (ex is not AssertionException && ex.StackTrace is { } trace)
        {
            string[] lines = trace.Split('\n').Take(6).Select(line => line.TrimEnd('\r')).ToArray();
            text.AppendLine().Append(string.Join(Environment.NewLine, lines));
        }
        if (ex.InnerException is { } inner) text.AppendLine().Append("  ---> ").Append(inner.GetType().Name).Append(": ").Append(inner.Message);
        return text.ToString();
    }

    private static void Report(TestResult result, bool quiet)
    {
        if (result.Status == TestStatus.Passed && quiet) return;
        string tag = result.Status switch { TestStatus.Passed => "PASS", TestStatus.Failed => "FAIL", _ => "SKIP" };
        Console.WriteLine($"{tag}  {result.Case.DisplayName}  ({result.Elapsed.TotalMilliseconds:F0} ms)");
        if (result.Message is not null && result.Status != TestStatus.Passed)
            foreach (string line in result.Message.Split('\n'))
                Console.WriteLine("      " + line.TrimEnd('\r'));
    }

    private static void WriteTsv(string path, IEnumerable<TestResult> results)
    {
        StringBuilder builder = new();
        builder.AppendLine("class\tmethod\tdisplay\tstatus\tms\tmessage");
        foreach (TestResult result in results)
        {
            string message = (result.Message ?? string.Empty).ReplaceLineEndings(" ").Replace('\t', ' ');
            builder.AppendLine(string.Join('\t', result.Case.ClassType.Name, result.Case.Method.Name, result.Case.DisplayName.ReplaceLineEndings(" ").Replace('\t', ' '),
                result.Status, result.Elapsed.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture), message));
        }
        File.WriteAllText(path, builder.ToString());
    }

    private sealed record RunOptions(string? Filter, bool ListOnly, string? TsvPath, TimeSpan Timeout, bool Quiet)
    {
        public static RunOptions Parse(string[] args)
        {
            string? filter = null, tsv = null;
            bool list = false, quiet = false;
            TimeSpan timeout = DefaultTestTimeout;
            for (int index = 0; index < args.Length; index++)
            {
                switch (args[index])
                {
                    case "--filter" when index + 1 < args.Length: filter = args[++index]; break;
                    case "--tsv" when index + 1 < args.Length: tsv = args[++index]; break;
                    case "--timeout" when index + 1 < args.Length: timeout = TimeSpan.FromSeconds(double.Parse(args[++index], CultureInfo.InvariantCulture)); break;
                    case "--list": list = true; break;
                    case "--quiet": quiet = true; break;
                    default: throw new ArgumentException($"Unknown or incomplete argument '{args[index]}'.");
                }
            }
            return new RunOptions(filter, list, tsv, timeout, quiet);
        }
    }

    /// <summary>Creates fixtures once per test class and injects them into test-class constructors.</summary>
    private sealed class ClassFixtures(Type classType) : IAsyncDisposable
    {
        private readonly Dictionary<Type, object> _fixtures = [];

        public async Task<object> CreateInstanceAsync()
        {
            ConstructorInfo constructor = classType.GetConstructors().OrderByDescending(candidateConstructor => candidateConstructor.GetParameters().Length).First();
            ParameterInfo[] parameters = constructor.GetParameters();
            object?[] arguments = new object?[parameters.Length];
            for (int index = 0; index < parameters.Length; index++)
                arguments[index] = await GetFixtureAsync(parameters[index].ParameterType).ConfigureAwait(false);
            return constructor.Invoke(arguments);
        }

        private async Task<object> GetFixtureAsync(Type fixtureType)
        {
            bool declared = classType.GetInterfaces().Any(interfaceType =>
                interfaceType.IsGenericType && interfaceType.GetGenericTypeDefinition() == typeof(IClassFixture<>) && interfaceType.GetGenericArguments()[0] == fixtureType);
            if (!declared)
                throw new InvalidOperationException($"{classType.Name} requires {fixtureType.Name} but does not implement IClassFixture<{fixtureType.Name}>.");

            if (_fixtures.TryGetValue(fixtureType, out object? existing)) return existing;
            object created = Activator.CreateInstance(fixtureType)!;
            if (created is IAsyncLifetime lifetime) await lifetime.InitializeAsync().ConfigureAwait(false);
            _fixtures[fixtureType] = created;
            return created;
        }

        public async ValueTask DisposeAsync()
        {
            foreach (object fixture in _fixtures.Values)
            {
                if (fixture is IAsyncLifetime lifetime) await lifetime.DisposeAsync().ConfigureAwait(false);
                if (fixture is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                else if (fixture is IDisposable disposable) disposable.Dispose();
            }
        }
    }

    internal enum TestStatus { Passed, Failed, Skipped }

    internal sealed record TestCase(Type ClassType, MethodInfo Method, object?[] Arguments, string? SkipReason)
    {
        public string DisplayName => Arguments.Length == 0
            ? $"{ClassType.Name}.{Method.Name}"
            : $"{ClassType.Name}.{Method.Name}({string.Join(", ", Arguments.Select(Assert.Format))})";
    }

    internal sealed record TestResult(TestCase Case, TestStatus Status, TimeSpan Elapsed, string? Message);
}
