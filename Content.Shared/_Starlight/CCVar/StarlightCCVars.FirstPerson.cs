using Robust.Shared.Configuration;

namespace Content.Shared._Starlight.CCVar;

public sealed partial class StarlightCCVars
{
    /// <summary>
    /// Whether the main viewport is drawn by the first-person raycasting renderer instead of the top-down one.
    /// </summary>
    public static readonly CVarDef<bool> FirstPerson =
        CVarDef.Create("first_person.enabled", false, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Horizontal field of view of the first-person renderer, in degrees.
    /// </summary>
    public static readonly CVarDef<float> FirstPersonFov =
        CVarDef.Create("first_person.fov", 90f, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Mouselook sensitivity multiplier.
    /// </summary>
    public static readonly CVarDef<float> FirstPersonSensitivity =
        CVarDef.Create("first_person.sensitivity", 1f, CVar.CLIENTONLY | CVar.ARCHIVE);

    /// <summary>
    /// Width in screen pixels of one rendered column. Higher is faster and chunkier.
    /// </summary>
    public static readonly CVarDef<int> FirstPersonColumnWidth =
        CVarDef.Create("first_person.column_width", 2, CVar.CLIENTONLY | CVar.ARCHIVE);
}
