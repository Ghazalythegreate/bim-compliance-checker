namespace BimChecker.Core.Rules;

/// <summary>
/// The closed vocabulary of checks and fixes the engine supports.
/// The AI importer may only propose these; anything else becomes a manual rule.
/// </summary>
public static class CheckTypes
{
    /// <summary>Listed properties must exist and be non-empty on every target element.</summary>
    public const string PropertyRequired = "property_required";
    /// <summary>Property value must match a regex (naming conventions, codes).</summary>
    public const string PropertyPattern = "property_pattern";
    /// <summary>Property value must be one of the allowed values.</summary>
    public const string PropertyInList = "property_in_list";
    /// <summary>Property value must NOT be one of the given values (e.g. Layer not in 0 / Defpoints).</summary>
    public const string PropertyNotInList = "property_not_in_list";
    /// <summary>Element's layer must equal the layer mapped for it in the profile (profile.layers).</summary>
    public const string LayerMapping = "layer_mapping";
    /// <summary>Network parts must be connected (pipes to structures, fittings to pipes, no open ends).</summary>
    public const string Connectivity = "connectivity";
    /// <summary>Elements must not duplicate or overlap each other.</summary>
    public const string NoDuplicates = "no_duplicates";
    /// <summary>A model-level value (units, coordinate system, file name...) must equal / match the expected value.</summary>
    public const string DocumentValue = "document_value";
    /// <summary>Named items (styles, layers, property sets, view templates) must exist in the model or template.</summary>
    public const string CollectionContains = "collection_contains";
    /// <summary>A named collection (warnings, unplaced views, design options) must have at most Max items.</summary>
    public const string CollectionMaxCount = "collection_max_count";
    /// <summary>
    /// A field on a title block / splash screen must equal an expected value built from the project's register
    /// (MIDP row of this model), the model's own values or the profile, e.g. "{Number}{Current Design Stage|$profile.splashScreen.stageSuffix}".
    /// With no expected value: the fields must be filled in. With no property: the model must be listed in the register.
    /// </summary>
    public const string FieldMatch = "field_match";

    public static readonly IReadOnlyCollection<string> All = new HashSet<string>
    {
        PropertyRequired, PropertyPattern, PropertyInList, PropertyNotInList, LayerMapping,
        Connectivity, NoDuplicates, DocumentValue, CollectionContains, CollectionMaxCount, FieldMatch,
    };
}

public static class FixTypes
{
    /// <summary>Suggest a corrected name built from the naming template.</summary>
    public const string Rename = "rename";
    /// <summary>Suggest a value for a parameter / property.</summary>
    public const string SetProperty = "set_property";
    /// <summary>Suggest moving the element to its mapped layer.</summary>
    public const string MoveToLayer = "move_to_layer";
    /// <summary>Delete or purge (unused views, design options, duplicates). Always needs approval.</summary>
    public const string Remove = "remove";
    /// <summary>Highlight + snapshot + written instruction; never changes geometry automatically.</summary>
    public const string Highlight = "highlight";
    /// <summary>Written instruction only.</summary>
    public const string Instruction = "instruction";

    public static readonly IReadOnlyCollection<string> All = new HashSet<string>
    {
        Rename, SetProperty, MoveToLayer, Remove, Highlight, Instruction,
    };

    /// <summary>Fix types that may be written to the model after approval. Geometry is never auto-fixed.</summary>
    public static readonly IReadOnlyCollection<string> AutoApplicable = new HashSet<string>
    {
        Rename, SetProperty, MoveToLayer, Remove,
    };
}
