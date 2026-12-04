using System.Security.Cryptography;
using System.Text;

namespace eThangAgent.WorkflowDomain;

/// <summary>The content fingerprint of a workflow script: a hash of its exact text, so an edit
///     of any kind is a different fingerprint.
///     <para>IT HAS TO BE STABLE ACROSS PROCESSES AND MACHINES, because the run that recorded it
///     may be resumed by a later process and the catalog that compares it may be read by a
///     different one. A hash of the text is; a timestamp or a path is not.</para>
///     <para>IT LIVES IN THE DOMAIN because three separate readers compare it - the runner that
///     records it, the resume that refuses a mismatch, and the catalog that reports a script as
///     changed - and three copies of the same hash would be three chances to disagree.</para>
///     </summary>
public static class WorkflowScriptFingerprint
{
  /// <summary>How many hex characters of the hash a fingerprint carries.
  ///     <para>SIXTEEN IS ENOUGH TO TELL TWO VERSIONS OF ONE SCRIPT APART and short enough to
  ///     read in a rendered run. It is not a security boundary: the fingerprint identifies
  ///     content, it does not authenticate it.</para></summary>
  private const int Length = 16;

  /// <summary>The fingerprint of <paramref name="script"/>.</summary>
  /// <param name="script">The script's text.</param>
  public static string Of(string script)
  {
    ArgumentNullException.ThrowIfNull(script);
    byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(script));
    return Convert.ToHexStringLower(hash)[..Length];
  }
}
