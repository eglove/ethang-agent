using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;

namespace eThangAgent.Roslyn.ACL.Tests;

/// <summary>Pins the only serializer shape a workflow journal can use without pinning the
///     submission assembly.
///     <para>THE FINDING THESE TESTS RECORD. Handing a script-declared type to System.Text.Json
///     retains it for the process lifetime on EVERY path measured - Serialize with a per-call
///     options instance, Serialize with the default singleton, and Deserialize with a per-call
///     instance all keep the collectible assembly alive past twenty forced collections. The
///     serializer's type cache is not per-options, so a fresh options instance does not help; it
///     makes it worse, because each instance is a new cache key. A journal that deserialized a
///     recorded value back into the script's own type would therefore pin one submission per
///     step, which is the 2026-10-19 leak with a different trigger.</para>
///     <para>THE SHAPE THAT WORKS. Project the value into default-context types first
///     (dictionary, list, primitives) and hand only THAT to the serializer - the projection
///     <c>ScriptValueJson</c> already performs for the exec engine. The serializer then caches
///     types that live in the default context forever, which pins nothing, and the collectible
///     assembly is reclaimed.</para></summary>
public class SerializerRetentionProbe
{
  /// <summary>The control: a collectible assembly loaded and unloaded with no serializer call is
  ///     reclaimed, so the probes below measure the serializer and not the probe.</summary>
  [Fact]
  public async Task Control_LoadAndUnload_IsReclaimed() =>
      await AssertCollectedAsync(Probe(static (_, _) => { }), "loading and unloading with no serializer call");

  /// <summary>The failure the journal must avoid, recorded so the constraint cannot be
  ///     rediscovered the expensive way.</summary>
  [Fact]
  public void Serialize_OfAScriptDeclaredType_RetainsIt() =>
      AssertRetained(Probe((type, instance) =>
          _ = JsonSerializer.Serialize(instance, type, PerCallOptions())),
          "JsonSerializer.Serialize given a script-declared type");

  /// <summary>The shape the journal uses: project to default-context types, then serialize.
  ///     </summary>
  [Fact]
  public async Task ProjectThenSerialize_IsReclaimed() =>
      await AssertCollectedAsync(Probe((type, instance) =>
      {
        Dictionary<string, object?> projected = [];
        foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
          projected[property.Name] = property.GetValue(instance);
        }

        string json = JsonSerializer.Serialize(projected, PerCallOptions());
        Dictionary<string, object?>? back = JsonSerializer.Deserialize<Dictionary<string, object?>>(
            json, PerCallOptions());
        Assert.NotNull(back);
        Assert.Equal(42, ((JsonElement)back["A"]!).GetInt32());
      }),
          "projecting a script-declared value into default-context types before serializing it");

  /// <summary>A fresh options instance per call, which is the shape the journal uses.
  ///     <para>Named decision (CA1869): the per-call instance IS the subject. Caching one is the
  ///     failure mode these probes measure, because a cached Type pins the collectible assembly.
  ///     </para></summary>
  private static JsonSerializerOptions PerCallOptions() => new();

  // Named decision (S1215): the assertion is about collectibility, which is observable only
  // after a forced collection.
#pragma warning disable S1215 // Do not force garbage collection
  private static async Task AssertCollectedAsync(WeakReference assembly, string operation)
  {
    for (int attempt = 0; attempt < 20 && assembly.IsAlive; attempt++)
    {
      GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
      GC.WaitForPendingFinalizers();
      GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
      if (assembly.IsAlive)
      {
        await Task.Delay(100, TestContext.Current.CancellationToken).ConfigureAwait(false);
      }
    }

    Assert.False(assembly.IsAlive,
        $"the collectible assembly stayed alive after {operation}; that shape pins a script-declared "
        + "type for the process lifetime and would leak one submission per workflow step");
  }

  private static void AssertRetained(WeakReference assembly, string operation)
  {
    for (int attempt = 0; attempt < 20 && assembly.IsAlive; attempt++)
    {
      GC.Collect();
      GC.WaitForPendingFinalizers();
      GC.Collect();
    }

    Assert.True(assembly.IsAlive,
        $"the collectible assembly was reclaimed after {operation}, so the constraint this test "
        + "records no longer holds and the journal may be simplified");
  }
#pragma warning restore S1215 // Do not force garbage collection

  [MethodImpl(MethodImplOptions.NoInlining)]
  private static WeakReference Probe(Action<Type, object> operation)
  {
    AssemblyLoadContext context = new("probe-" + Guid.NewGuid().ToString("N"), isCollectible: true);
    Assembly loaded = context.LoadFromStream(ProbeAssembly.Stream());
    Type type = loaded.GetType("Probe", throwOnError: true)!;
    object instance = Activator.CreateInstance(type)!;
    type.GetProperty("A")!.SetValue(instance, 42);

    operation(type, instance);

    context.Unload();
    return new WeakReference(loaded);
  }
}
