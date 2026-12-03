namespace eThangAgent.WorkflowDomain;

/// <summary>Signals an argument of the wrong SHAPE at the workflow domain boundary - a status
///     value outside its enum, an id that cannot name a row. Public only because CA1064 forbids
///     non-public exception types; expected failures travel as DomainErrors through Result
///     instead.</summary>
public sealed class WorkflowInputException : Exception
{
  public WorkflowInputException() : base("Invalid workflow input.") { }

  public WorkflowInputException(string message) : base(message) { }

  public WorkflowInputException(string message, Exception innerException)
      : base(message, innerException) { }
}
