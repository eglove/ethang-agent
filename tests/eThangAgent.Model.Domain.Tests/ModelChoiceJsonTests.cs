using eThangAgent.SharedKernel;

namespace eThangAgent.ModelDomain.Tests;

/// <summary>The one JSON shape a model choice travels in: the HTTP API's request body, the
///     agent.launch tool's argument, and the stored preference all read and write this
///     document. The parse is strict - unknown members, wrong types, and unknown enum names
///     are refused by name - so a typo can never silently fall back to a default the caller
///     never asked for.</summary>
public class ModelChoiceJsonTests
{
  private const string InvalidChoice = "InvalidModelChoice";

  [Fact]
  public void RoundTrip_CarriesEveryMember()
  {
    ModelChoice original = Ok(ModelChoice.Create(
        entries: [new ModelSelectionEntry("a/b"), new ModelSelectionEntry("c/d", ModelVendors.Cloudflare)],
        variant: ModelVariant.Nitro,
        retention: RetentionPolicy.SafetyRetention,
        effort: ReasoningEffort.High,
        temperature: 0.2f,
        maxTokens: 2048,
        topP: 0.9f,
        topK: 40,
        frequencyPenalty: 0.1f,
        presencePenalty: 0.2f,
        repetitionPenalty: 1.1f,
        minP: 0.05f,
        topA: 0.8f,
        seed: 7,
        verbosity: VerbosityLevel.High,
        parallelToolCalls: false,
        providerSettings: /*lang=json,strict*/ "{\"a\":1}",
        mode: ModelListMode.RoundRobin));

    Result<ModelChoice> restored = ModelChoiceJson.Parse(ModelChoiceJson.Serialize(original));

    Assert.True(restored.IsSuccess, restored.Error?.Message);
    Assert.Equal(original, restored.Value);
  }

  [Fact]
  public void Serialize_OmitsEveryUnstatedMember()
  {
    // The document a picker save writes is the shape the stored preference has always had,
    // so a stored row keeps reading and a reader sees only what was actually chosen.
    ModelChoice choice = Ok(ModelChoice.Create(
        entries: [new ModelSelectionEntry("a"), new ModelSelectionEntry("b")],
        variant: ModelVariant.Nitro,
        retention: RetentionPolicy.ZeroDataRetention));

    Assert.Equal(
        /*lang=json,strict*/ "{\"Models\":[\"a\",\"b\"],\"Variant\":\"Nitro\",\"Retention\":\"ZeroDataRetention\"}",
        ModelChoiceJson.Serialize(choice));
  }

  [Fact]
  public void Parse_ReadsTheStoredSelectionDocument()
  {
    string stored = ModelSelection.Create(["a", "b"], ModelVariant.Floor,
        RetentionPolicy.SafetyRetention).Value!.Serialize();

    Result<ModelChoice> parsed = ModelChoiceJson.Parse(stored);

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal(["a", "b"], parsed.Value.Entries!.Select(entry => entry.ModelId));
    Assert.Equal(ModelVariant.Floor, parsed.Value.Variant);
    Assert.Equal(RetentionPolicy.SafetyRetention, parsed.Value.Retention);
    Assert.Null(parsed.Value.Effort);
  }

  [Fact]
  public void Parse_RefusesAnUnknownMemberByName()
  {
    Result<ModelChoice> parsed = ModelChoiceJson.Parse(
        /*lang=json,strict*/ "{\"models\":[\"a\"],\"temperaturee\":0.2}");

    Assert.False(parsed.IsSuccess);
    Assert.Equal(InvalidChoice, parsed.Error.Code);
    Assert.Contains("temperaturee", parsed.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Parse_RefusesANonObject()
  {
    Result<ModelChoice> parsed = ModelChoiceJson.Parse("\"a/b\"");

    Assert.False(parsed.IsSuccess);
    Assert.Equal(InvalidChoice, parsed.Error.Code);
  }

  [Fact]
  public void Parse_RefusesAnEmptyDocument()
  {
    Result<ModelChoice> parsed = ModelChoiceJson.Parse("   ");

    Assert.False(parsed.IsSuccess);
    Assert.Equal(InvalidChoice, parsed.Error.Code);
  }

  [Theory]
  [InlineData("variant", "Turbo")]
  [InlineData("retention", "Forever")]
  [InlineData("effort", "Extreme")]
  [InlineData("verbosity", "loud")]
  [InlineData("mode", "Sideways")]
  public void Parse_RefusesAnUnknownEnumName(string member, string value)
  {
    Result<ModelChoice> parsed = ModelChoiceJson.Parse(
        "{\"" + member + "\":\"" + value + "\"}");

    Assert.False(parsed.IsSuccess);
    Assert.Equal(InvalidChoice, parsed.Error.Code);
    Assert.Contains(value, parsed.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Parse_RefusesANumericEnumValue()
  {
    // Enum.TryParse alone accepts "5" and hands back an out-of-range member the domain
    // never defined; the parse requires a DEFINED member.
    Result<ModelChoice> parsed = ModelChoiceJson.Parse(
        /*lang=json,strict*/ "{\"variant\":\"5\"}");

    Assert.False(parsed.IsSuccess);
    Assert.Equal(InvalidChoice, parsed.Error.Code);
  }

  [Fact]
  public void Parse_RefusesAWrongType()
  {
    Result<ModelChoice> parsed = ModelChoiceJson.Parse(
        /*lang=json,strict*/ "{\"temperature\":\"warm\"}");

    Assert.False(parsed.IsSuccess);
    Assert.Equal(InvalidChoice, parsed.Error.Code);
  }

  [Fact]
  public void Parse_RefusesAnOutOfRangeKnob()
  {
    Result<ModelChoice> parsed = ModelChoiceJson.Parse(
        /*lang=json,strict*/ "{\"topP\":2.5}");

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidModel", parsed.Error.Code);
  }

  [Fact]
  public void Parse_RefusesAMixedModelsArray()
  {
    Result<ModelChoice> parsed = ModelChoiceJson.Parse(
        /*lang=json,strict*/ "{\"models\":[\"a\",{\"ModelId\":\"b\"}]}");

    Assert.False(parsed.IsSuccess);
    Assert.Equal(InvalidChoice, parsed.Error.Code);
  }

  [Fact]
  public void Parse_ReadsAVendorEntry()
  {
    Result<ModelChoice> parsed = ModelChoiceJson.Parse(
        /*lang=json,strict*/ "{\"models\":[{\"ModelId\":\"c/d\",\"Provider\":\"cloudflare\"}]}");

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal([new ModelSelectionEntry("c/d", ModelVendors.Cloudflare)], parsed.Value.Entries);
  }

  [Fact]
  public void Parse_ReadsTheListMode()
  {
    Result<ModelChoice> parsed = ModelChoiceJson.Parse(
        /*lang=json,strict*/ "{\"models\":[\"a\",\"b\"],\"mode\":\"RoundRobin\"}");

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal(ModelListMode.RoundRobin, parsed.Value.Mode);
  }

  [Fact]
  public void Parse_RestoresTheRetiredCacheFloorVariantAsCheapest()
  {
    Result<ModelChoice> parsed = ModelChoiceJson.Parse(
        /*lang=json,strict*/ "{\"models\":[\"a\"],\"variant\":\"CacheFloor\"}");

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal(ModelVariant.Cheapest, parsed.Value.Variant);
  }

  private static ModelChoice Ok(Result<ModelChoice> result)
      => result.IsSuccess
          ? result.Value
          : throw new InvalidOperationException(result.Error?.Message);
}
