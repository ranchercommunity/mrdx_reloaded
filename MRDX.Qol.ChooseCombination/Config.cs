using System.ComponentModel;
using MRDX.Qol.ChooseCombination.Template.Configuration;

namespace MRDX.Qol.ChooseCombination;

public class Config : Configurable<Config>
{
    [DisplayName("Highlight selected result")]
    [Description("On - Highlights selected result in combination list. Off - Use the logger to determine the selected result")]
    [DefaultValue(true)]
    public bool HighlightResult { get; set; } = true;

    [DisplayName("Play selection sound")]
    [Description("Plays a sound when moving through choices")]
    [DefaultValue(true)]
    public bool PlayMoveSound { get; set; } = true;
}

/// <summary>
///     Allows you to override certain aspects of the configuration creation process (e.g. create multiple configurations).
///     Override elements in <see cref="ConfiguratorMixinBase" /> for finer control.
/// </summary>
public class ConfiguratorMixin : ConfiguratorMixinBase
{
    // 
}
