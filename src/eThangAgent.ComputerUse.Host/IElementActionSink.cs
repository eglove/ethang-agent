namespace eThangAgent.ComputerUse.Host;

/// <summary>The element-op surface the input dispatcher routes to (fix round 5):
///     click invokes, scroll uses the UIA scroll pattern, type focuses. UiaElementOps
///     implements it over the real walk cache; tests wire journaling doubles through
///     the same seam. Every method answers an honest BrokerResponse - accepted after a
///     real pattern call, a typed wire error otherwise.</summary>
public interface IElementActionSink
{
  /// <summary>Clicks the element through its own pattern. The box is the element's
  ///     observe-row token, which a refusal names so the caller can fall back to a
  ///     coordinate; null when the caller holds no observation to take it from.</summary>
  /// <param name="element">The element index.</param>
  /// <param name="box">The element's box token as an observe row renders it, or null.</param>
  BrokerResponse Invoke(int element, string? box);

  BrokerResponse Focus(int element);

  BrokerResponse Scroll(int element, string direction, int pages);

  /// <summary>Selects the named option in a combo box, list, or option group.</summary>
  BrokerResponse SelectOption(int element, string value);
}
