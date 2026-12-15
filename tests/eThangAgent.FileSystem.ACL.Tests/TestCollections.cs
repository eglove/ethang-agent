namespace eThangAgent.FileSystem.ACL.Tests;

/// <summary>Allocation read from <c>GC.GetTotalAllocatedBytes</c> is a process-wide counter,
///     so a test that asserts on it runs serially against every other collection in the
///     assembly.</summary>
// xUnit discovers a collection definition only when its type is public.
#pragma warning disable CA1515 // Types can be made internal
[CollectionDefinition("ProcessWideAllocation", DisableParallelization = true)]
public sealed class ProcessWideAllocationCollections { }
#pragma warning restore CA1515
