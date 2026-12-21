using CSharpFunctionalExtensions;

namespace Harbor.Evals.Planning;

internal sealed record ScheduledAttempt(string TaskId, int Attempt, string Arm);

internal static class AttemptScheduler
{
    public static Result<IReadOnlyList<ScheduledAttempt>> Build(
        IReadOnlyList<string> taskIds,
        int attemptsPerTask,
        IReadOnlyList<string> arms,
        int seed)
    {
        if (taskIds is null || taskIds.Count == 0)
            return Result.Failure<IReadOnlyList<ScheduledAttempt>>("No tasks to schedule.");
        if (attemptsPerTask <= 0)
            return Result.Failure<IReadOnlyList<ScheduledAttempt>>("attemptsPerTask must be positive.");
        if (arms is null || (arms.Count != 1 && arms.Count != 2))
            return Result.Failure<IReadOnlyList<ScheduledAttempt>>("Schedule expects one or two arms.");
        if (arms.Distinct(StringComparer.Ordinal).Count() != arms.Count)
            return Result.Failure<IReadOnlyList<ScheduledAttempt>>("Schedule arms must be distinct.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in taskIds)
        {
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
                return Result.Failure<IReadOnlyList<ScheduledAttempt>>("Task ids must be non-empty and unique.");
        }

        var rng = new DeterministicRng(seed);
        string[] orderedTasks = taskIds.ToArray();
        Shuffle(orderedTasks, rng);

        var schedule = new List<ScheduledAttempt>(taskIds.Count * attemptsPerTask * arms.Count);
        if (arms.Count == 1)
        {
            foreach (string task in orderedTasks)
            {
                for (int attempt = 1; attempt <= attemptsPerTask; attempt++)
                    schedule.Add(new ScheduledAttempt(task, attempt, arms[0]));
            }

            return Result.Success<IReadOnlyList<ScheduledAttempt>>(schedule);
        }

        int taskCount = orderedTasks.Length;
        int[] startArms = new int[taskCount];
        if (attemptsPerTask % 2 == 1)
        {
            int baselineStarts = taskCount / 2;
            int treatmentStarts = taskCount - baselineStarts;
            if (taskCount % 2 == 1 && rng.NextInt(2) == 0)
                (baselineStarts, treatmentStarts) = (treatmentStarts, baselineStarts);

            var starts = new List<int>(taskCount);
            for (int i = 0; i < baselineStarts; i++)
                starts.Add(0);
            for (int i = 0; i < treatmentStarts; i++)
                starts.Add(1);
            Shuffle(starts, rng);
            for (int i = 0; i < taskCount; i++)
                startArms[i] = starts[i];
        }
        else
        {
            for (int i = 0; i < taskCount; i++)
                startArms[i] = rng.NextInt(2);
        }

        for (int taskIndex = 0; taskIndex < orderedTasks.Length; taskIndex++)
        {
            string task = orderedTasks[taskIndex];
            int start = startArms[taskIndex];
            for (int attempt = 1; attempt <= attemptsPerTask; attempt++)
            {
                int first = (start + attempt - 1) % 2;
                schedule.Add(new ScheduledAttempt(task, attempt, arms[first]));
                schedule.Add(new ScheduledAttempt(task, attempt, arms[1 - first]));
            }
        }

        return Result.Success<IReadOnlyList<ScheduledAttempt>>(schedule);
    }

    private static void Shuffle<T>(IList<T> items, DeterministicRng rng)
    {
        for (int i = items.Count - 1; i > 0; i--)
        {
            int j = rng.NextInt(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }
}
