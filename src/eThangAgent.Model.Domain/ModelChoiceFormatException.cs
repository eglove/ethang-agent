namespace eThangAgent.ModelDomain;

/// <summary>Signals a model choice document that does not match the shape: an unknown member,
///     a wrong type, or an enum name this build does not define. Caught at the parse boundary
///     and turned into the named InvalidModelChoice refusal; expected failures travel as
///     DomainErrors through Result instead.</summary>
public sealed class ModelChoiceFormatException : Exception
{
  public ModelChoiceFormatException() : base("Invalid model choice document.") { }

  public ModelChoiceFormatException(string message) : base(message) { }

  public ModelChoiceFormatException(string message, Exception innerException)
      : base(message, innerException) { }
}
