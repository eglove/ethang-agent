namespace eThangAgent.Composition.Tests;

/// <summary>The name of the collection whose members run serially against the whole assembly.</summary>
internal static class ProcessGlobal
{
  /// <summary>Collection name for tests that assert on process-global state.</summary>
  internal const string Ledger = "ProcessGlobalLedger";
}

/// <summary>ETHANG_AGENT_DB selects the app database file — the bootstrap location of
///     the store itself (chicken-and-egg keeps it an environment variable), and the
///     test seam. It is database LOCATION, not app configuration: every setting lives
///     in app preferences now. The variable is process-global, so every test class
///     that sets it is a member of this collection and runs serially with the
///     others.
///     <para>That membership is not a convention: <c>DoctrineTests.ProcessGlobalState_IsSerializedByRuleNotConvention</c>
///     fails the build for a test file that sets this variable, or moves the process
///     working directory, without a collection attribute.</para></summary>
// Named decision (CA1515): xUnit requires the collection definition type to be public
// for discovery; internal would silently split the collection into per-class runs.
#pragma warning disable CA1515 // Types can be made internal
[CollectionDefinition("EnvironmentSensitive")]
public sealed class EnvironmentSensitiveCollections { }

/// <summary>For a test that asserts on a PROCESS-GLOBAL value nothing else in the assembly
///     writes: <see cref="HostProcessLedger"/>. Its facts are recorded
///     by every session-opening test in the assembly, so a class that clears the ledger and
///     then asserts it holds exactly one fact is racing those tests. Membership serializes the
///     class against the rest of the assembly, which is what makes the assertion mean what it
///     says.</summary>
[CollectionDefinition(ProcessGlobal.Ledger, DisableParallelization = true)]
public sealed class ProcessGlobalLedgerCollections { }
#pragma warning restore CA1515
