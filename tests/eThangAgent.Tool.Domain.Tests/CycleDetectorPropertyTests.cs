using CsCheck;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>Property tests for the cycle detector: arbitrary graphs never throw, an all-deferred
///     graph never reports a deadlock risk, and an eager self-edge is never clean.</summary>
[Trait("Category", "Property")]
public class CycleDetectorPropertyTests
{
  private static readonly Gen<string> GenNode = Gen.Int[0, 4].Select(i => $"n{i}");

  private static readonly Gen<DependencyEdge> GenEdge =
      from source in GenNode
      from target in GenNode
      from deferred in Gen.Bool
      select new DependencyEdge(source, target, deferred);

  private static readonly Gen<(string[] Entries, DependencyEdge[] Edges)> GenGraph =
      from entries in GenNode.Array[0, 4]
      from edges in GenEdge.Array[0, 8]
      select (entries, edges);

  [Fact]
  public void Detect_ArbitraryGraph_NeverThrows()
  {
    GenGraph.Sample(graph =>
    {
      Result<CycleReport> report = CycleDetector.Detect(graph.Entries, graph.Edges);
      Assert.True(report.IsSuccess || report.Error is not null);
    });
  }

  [Fact]
  public void Detect_AllDeferredEdges_NeverDeadlockRisk()
  {
    GenGraph.Sample(graph =>
    {
      DependencyEdge[] deferred = [.. graph.Edges.Select(e => new DependencyEdge(e.From, e.To, true))];
      Result<CycleReport> report = CycleDetector.Detect(graph.Entries, deferred);
      Assert.True(report.IsSuccess
          && report.Value.ReachableCycles.All(cycle => cycle.Verdict == CycleVerdict.Latent));
    });
  }

  [Fact]
  public void Detect_EagerSelfEdge_IsNeverClean()
  {
    GenNode.Sample(node =>
    {
      Result<CycleReport> report = CycleDetector.Detect([node], [new DependencyEdge(node, node, false)]);
      Assert.True(report.IsSuccess && !report.Value.IsClean);
    });
  }
}
