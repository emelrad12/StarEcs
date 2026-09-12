using System.Collections;
using System.Reflection;

namespace StarEcs.Benchmarks;

internal static class WorkerThreadPriority
{
    internal static void SetHighest(object scheduler, int expectedWorkerCount)
    {
        var schedulerType = scheduler.GetType();
        var workers = GetWorkers(scheduler, schedulerType);
        var configuredCount = 0;

        foreach (var worker in workers)
        {
            if (worker == null)
            {
                continue;
            }

            var threadField = worker.GetType().GetField("_thread", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException($"Could not find the worker thread field on {worker.GetType().FullName}.");

            var thread = threadField.GetValue(worker) as Thread
                ?? throw new InvalidOperationException($"The worker thread field on {worker.GetType().FullName} was not a Thread.");

            thread.Priority = ThreadPriority.Highest;
            if (thread.Priority != ThreadPriority.Highest)
            {
                throw new InvalidOperationException($"Could not set {thread.Name ?? "worker"} to highest priority.");
            }

            configuredCount++;
        }

        if (configuredCount != expectedWorkerCount)
        {
            throw new InvalidOperationException($"Expected {expectedWorkerCount} workers on {schedulerType.FullName}, but configured {configuredCount}.");
        }
    }

    private static IEnumerable GetWorkers(object scheduler, Type schedulerType)
    {
        var workersField = schedulerType.GetField("_workers", BindingFlags.Instance | BindingFlags.NonPublic);
        if (workersField?.GetValue(scheduler) is IEnumerable fieldWorkers)
        {
            return fieldWorkers;
        }

        var workersProperty = schedulerType.GetProperty("Workers", BindingFlags.Instance | BindingFlags.NonPublic);
        if (workersProperty?.GetValue(scheduler) is IEnumerable propertyWorkers)
        {
            return propertyWorkers;
        }

        throw new InvalidOperationException($"Could not find workers on {schedulerType.FullName}.");
    }
}
