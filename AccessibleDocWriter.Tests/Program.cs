using System.Diagnostics;
using System.Globalization;
using System.Reflection;

namespace AccessibleDocWriter.Tests;

/// <summary>Marks a public static parameterless method as a test.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute
{
}

public sealed class AssertionException(string message) : Exception(message);

public static class Assert
{
    public static void True(bool condition, string message = "expected true")
    {
        if (!condition) throw new AssertionException(message);
    }

    public static void False(bool condition, string message = "expected false") => True(!condition, message);

    public static void Equal<T>(T expected, T actual, string? what = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertionException($"{what ?? "value"}: expected «{expected}», got «{actual}»");
    }

    public static void Near(double expected, double actual, double tolerance = 1e-9, string? what = null)
    {
        if (Math.Abs(expected - actual) > tolerance)
            throw new AssertionException($"{what ?? "value"}: expected {expected}, got {actual}");
    }

    public static void NotNull(object? value, string what = "value")
    {
        if (value is null) throw new AssertionException(what + " is null");
    }

    public static void Contains(string part, string whole, string? what = null)
    {
        if (!whole.Contains(part, StringComparison.Ordinal))
            throw new AssertionException($"{what ?? "text"}: «{part}» not found");
    }

    public static void Lacks(string part, string whole, string? what = null)
    {
        if (whole.Contains(part, StringComparison.Ordinal))
            throw new AssertionException($"{what ?? "text"}: «{part}» found, but must not be there");
    }

    public static void Empty<T>(IEnumerable<T> items, string what)
    {
        var list = items.ToList();
        if (list.Count > 0) throw new AssertionException(what + ":\n  " + string.Join("\n  ", list));
    }

    public static T Throws<T>(Action action, string what = "action") where T : Exception
    {
        try
        {
            action();
        }
        catch (T ex)
        {
            return ex;
        }

        throw new AssertionException(what + " did not throw " + typeof(T).Name);
    }
}

/// <summary>
/// A small test runner: no test framework packages, so the project builds offline.
/// Runs every [Test] method; exit code 0 when all pass. Run from the Tests folder:
///   dotnet run                 all tests
///   dotnet run -- pdf          only tests whose name contains "pdf"
///   dotnet run -- --samples D  writes sample.pdf and sample.docx into folder D, for a validator
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        // Tests are written for a German machine, the most demanding case (decimal comma).
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        CultureInfo.CurrentUICulture = new CultureInfo("de-DE");

        if (args.Length == 2 && args[0] == "--samples")
        {
            Samples.WriteTo(args[1]);
            return 0;
        }

        var filter = args.FirstOrDefault();
        var tests = typeof(Program).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => m.GetCustomAttribute<TestAttribute>() is not null)
            .OrderBy(m => m.DeclaringType!.Name).ThenBy(m => m.Name)
            .Where(m => filter is null || (m.DeclaringType!.Name + "." + m.Name).Contains(filter, StringComparison.OrdinalIgnoreCase))
            .ToList();

        int passed = 0, failed = 0;
        var total = Stopwatch.StartNew();
        foreach (var test in tests)
        {
            var name = test.DeclaringType!.Name + "." + test.Name;
            var watch = Stopwatch.StartNew();
            try
            {
                test.Invoke(null, null);
                passed++;
                Console.WriteLine($"  ok    {name} ({watch.ElapsedMilliseconds} ms)");
            }
            catch (TargetInvocationException ex)
            {
                failed++;
                var inner = ex.InnerException ?? ex;
                Console.WriteLine($"  FAIL  {name}\n        {inner.GetType().Name}: {inner.Message}");
                if (inner is not AssertionException) Console.WriteLine(inner.StackTrace);
            }
        }

        Console.WriteLine();
        Console.WriteLine($"{passed} passed, {failed} failed, {total.Elapsed.TotalSeconds:0.0} s");
        return failed == 0 ? 0 : 1;
    }
}
