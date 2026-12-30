using Xunit.Sdk;
using Xunit.v3;

namespace eThangAgent.TestSupport;

/// <summary>xUnit's discoverer with two additions: every test case it reports is passed through
///     <see cref="CeilingTestCases.WithCeiling"/> first, so the ceiling reaches every test
///     without a single attribute changing, and a method whose traits name a category in
///     <see cref="ExcludedTestCategories"/> is reported as no test at all, so a run can leave a
///     tier out without the runner's filter language having to understand traits.
///     <para>WHY THE DISCOVERY CALLBACK AND NOT THE DISCOVERER CACHE: xUnit builds a case from
///     the fact attribute's discoverer, and substituting that discoverer means seeding a cache
///     the framework owns and rebuilds. Wrapping the callback is the point where every case has
///     been built and none has been reported yet, so it covers facts, theories, and any future
///     case shape uniformly - including a test that names its own discoverer.</para>
///     <para>WHY THE METHOD AND NOT THE CASE: a case is already built by the time the callback
///     sees it and a subclass case cannot be rebuilt without losing what it carries, while the
///     method's traits are available before any case exists and cover every case shape.</para>
///     </summary>
public sealed class CeilingTestFrameworkDiscoverer(
    IXunitTestAssembly testAssembly, IXunitTestCollectionFactory collectionFactory)
    : XunitTestFrameworkDiscoverer(testAssembly, collectionFactory)
{
  protected override ValueTask<bool> FindTestsForMethod(IXunitTestMethod testMethod,
      ITestFrameworkDiscoveryOptions discoveryOptions, Func<ITestCase, ValueTask<bool>> discoveryCallback)
  {
    ArgumentNullException.ThrowIfNull(testMethod);
    return ExcludedTestCategories.Excludes(testMethod.Traits)
        ? ValueTask.FromResult(true)
        : base.FindTestsForMethod(testMethod, discoveryOptions, WithCeiling(discoveryCallback));
  }

  protected override ValueTask<bool> FindTestsForType(IXunitTestClass testClass,
      ITestFrameworkDiscoveryOptions discoveryOptions, Func<ITestCase, ValueTask<bool>> discoveryCallback)
      => base.FindTestsForType(testClass, discoveryOptions, WithCeiling(discoveryCallback));

  /// <summary>The callback with the ceiling applied to each case it reports.</summary>
  private static Func<ITestCase, ValueTask<bool>> WithCeiling(Func<ITestCase, ValueTask<bool>> callback)
      => testCase => callback(testCase is IXunitTestCase xunit
          ? CeilingTestCases.WithCeiling(xunit)
          : testCase);
}
