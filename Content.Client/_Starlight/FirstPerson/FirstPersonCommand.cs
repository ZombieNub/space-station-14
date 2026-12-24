using Content.Shared._Starlight.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.Console;

namespace Content.Client._Starlight.FirstPerson;

public sealed partial class FirstPersonCommand : LocalizedCommands
{
    [Dependency] private IConfigurationManager _cfg = default!;

    public override string Command => "firstperson";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
        => _cfg.SetCVar(StarlightCCVars.FirstPerson, !_cfg.GetCVar(StarlightCCVars.FirstPerson));
}
