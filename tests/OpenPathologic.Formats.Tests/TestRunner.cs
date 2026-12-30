namespace OpenPathologic.Formats.Tests;

/// <summary>Minimal console test runner: counts results and prints PASS or FAIL per test.</summary>
internal sealed class TestRunner
{
    public int TestCount { get; private set; }
    public int FailureCount { get; private set; }

    public void Test(string name, Action body)
    {
        TestCount++;
        try { body(); Console.WriteLine($"PASS {name}"); }
        catch (Exception exception) { FailureCount++; Console.Error.WriteLine($"FAIL {name}: {exception.Message}"); }
    }

    public static void Check(bool condition)
    {
        if (!condition) throw new TestFailureException("Assertion failed");
    }

    // Exact type by default: a subclass or another category fails the test.
    public static T Throws<T>(Action action, bool exact = true) where T : Exception
    {
        try { action(); }
        catch (T exception) when (!exact || exception.GetType() == typeof(T)) { return exception; }
        catch (Exception exception)
        {
            throw new TestFailureException(
                $"Expected {typeof(T).Name}, got {exception.GetType().Name}: {exception.Message}");
        }
        throw new TestFailureException($"Expected {typeof(T).Name}, nothing thrown");
    }
}

/// <summary>Assertion failure of this runner; kept distinct from the exceptions under test.</summary>
internal sealed class TestFailureException(string message) : Exception(message);
