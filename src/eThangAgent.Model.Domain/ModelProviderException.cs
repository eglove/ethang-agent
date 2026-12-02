using eThangAgent.SharedKernel;

namespace eThangAgent.ModelDomain;

/// <summary>A provider call that failed, carried as an exception because
///     <see cref="Microsoft.Extensions.AI.IChatClient"/> has no error channel. <see cref="Code"/>
///     is the failing <see cref="DomainError.Code"/> verbatim, so a caller can classify the
///     failure exactly as it classifies the same failure from the provider directly.</summary>
public sealed class ModelProviderException : Exception
{
  public ModelProviderException() => Code = string.Empty;

  public ModelProviderException(string message)
      : base(message) => Code = string.Empty;

  public ModelProviderException(string message, Exception innerException)
      : base(message, innerException) => Code = string.Empty;

  /// <summary>The failing domain error's code and message, carried verbatim.</summary>
  public ModelProviderException(DomainError error)
      : base(error?.Message)
  {
    ArgumentNullException.ThrowIfNull(error);
    Code = error.Code;
  }

  public ModelProviderException(DomainError error, Exception innerException)
      : base(error?.Message, innerException)
  {
    ArgumentNullException.ThrowIfNull(error);
    Code = error.Code;
  }

  /// <summary>The domain error code this failure carries, or an empty string when the
  ///     exception was constructed without one.</summary>
  public string Code { get; }
}
