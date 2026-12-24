using eThangAgent.ModelDomain;

namespace eThangAgent.Composition;

/// <summary>Static, always-present guidance on what an <c>@</c> reference in a user message is:
///     a pointer the user wrote, not content the harness fetched. A skill the user named is
///     loaded before the model acts on the message; a file is read when the model needs it.
///     Rides every request, root and children alike.</summary>
public sealed class ReferencesPromptProvider : ISystemPromptProvider
{
  /// <summary>The guidance text. It names the annotation the composer appends, so a model that
  ///     receives one knows where the paths came from.</summary>
  public const string Guidance =
      "A message may name a file or a skill with @name, and the harness resolves each one to " +
      "what it names WITHOUT loading it: a file becomes its path, a skill becomes its name and " +
      "description. A [references] annotation on the message lists them; nothing in it is file " +
      "content or skill body. A skill the user named is loaded with skill_view before you act " +
      "on the message unless the annotation says it is already loaded. A file is read with the " +
      "read tool when you need it. A quoted reference " +
      "(@\"C:\\...\") also grants that path to the session, read-only, so the read tools reach " +
      "it for the rest of the session.";

  public string Build() => Guidance;
}
