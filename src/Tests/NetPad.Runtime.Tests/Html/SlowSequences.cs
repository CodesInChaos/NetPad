namespace NetPad.Runtime.Tests.Html;

/// <summary>
/// Sequences that hold back their items, for testing output that is produced in parts.
/// </summary>
internal static class SlowSequences
{
    /// <summary>
    /// Yields numbers starting at 1, calling <paramref name="wait"/> before each number after the first,
    /// up to <paramref name="waitUntil"/>.
    /// </summary>
    public static IEnumerable<int> Numbers(int count, Action wait, int waitUntil = int.MaxValue)
    {
        for (int number = 1; number <= count; number++)
        {
            if (number > 1 && number <= waitUntil)
            {
                wait();
            }

            yield return number;
        }
    }

    /// <summary>
    /// Yields 1, calls <paramref name="wait"/>, then fails.
    /// </summary>
    public static IEnumerable<int> FailingNumbers(Action wait)
    {
        yield return 1;
        wait();
        throw new InvalidOperationException("ran out of numbers");
    }
}
