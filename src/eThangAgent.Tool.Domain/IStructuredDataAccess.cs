using System.Text.Json;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>The structured-data formats data_query understands.</summary>
public enum StructuredDataFormat
{
  Json,
  Yaml,
}

/// <summary>Parses a structured-data file into a uniform JSON tree and renders a tree back
///     to text. JSON and YAML share one tree so the query and validation logic is written
///     once. A parse or read failure is a typed <see cref="DomainError"/>, never an exception.</summary>
public interface IStructuredDataAccess
{
  /// <summary>Reads and parses the file at <paramref name="path"/> (an absolute,
  ///     resolver-resolved path) as <paramref name="format"/>.</summary>
  Task<Result<JsonElement>> ParseAsync(string path, StructuredDataFormat format, CancellationToken ct = default);

  /// <summary>Renders <paramref name="document"/> as text in <paramref name="format"/>.</summary>
  Task<Result<string>> RenderAsync(JsonElement document, StructuredDataFormat format, CancellationToken ct = default);
}
