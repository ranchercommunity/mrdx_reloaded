using System.Drawing;
using MRDX.Base.Mod.Interfaces;
using MRDX.Qol.SkipDrillAnim.Template;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X86;
using Reloaded.Memory.Sources;
using Reloaded.Mod.Interfaces;
using CallingConventions = Reloaded.Hooks.Definitions.X86.CallingConventions;

namespace MRDX.Qol.SkipDrillAnim;

/// <summary>
///     Your mod logic goes here.
/// </summary>
public class Mod : ModBase // <= Do not Remove.
{
    // CModeTrain state that starts the drill animation
    [HookDef(BaseGame.Mr2, Region.Us,
        "55 8B EC 83 EC 08 56 57 8B 7D 08 8B CF E8 ?? ?? ?? ?? 8B 75 10 51 6A 00 6A 00 8B 4E 28")]
    [Function(CallingConventions.Cdecl)]
    public delegate int DrillAnimationStart(nint mode, nint child, nint context);

    // Waits for the animation to end. Shared with Errantry scene after battling, so we need to use external state to check what mode we are in if we use this.
    [HookDef(BaseGame.Mr2, Region.Us, "55 8B EC 8B 45 10 8B 48 2C 83 79 7C 00 75 10 8B 01 FF 50 5C")]
    [Function(CallingConventions.Cdecl)]
    public delegate int DrillAnimationWait(nint mode, nint child, nint context);

    [HookDef(BaseGame.Mr2, Region.Us, "56 8B F1 C7 46 7C 01 00 00 00 C7 46 74 01 00 00 00")]
    [Function(CallingConventions.MicrosoftThiscall)]
    public delegate int AnimationFinish(nint animation);

    [HookDef(BaseGame.Mr2, Region.Us,
    "55 8B EC 56 8B 75 08 57 F6 46 0C 03 74 0A C7 86 48 01 00 00")]
    [Function(CallingConventions.Cdecl)]
    public delegate int ErrantryAnimationWait(nint mode, nint child, nint context);

    /// <summary>
    ///     Provides access to the Reloaded.Hooks API.
    /// </summary>
    /// <remarks>This is null if you remove dependency on Reloaded.SharedLib.Hooks in your mod.</remarks>
    private readonly IReloadedHooks? _hooks;

    /// <summary>
    ///     Provides access to the Reloaded logger.
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    ///     The configuration of the currently executing mod.
    /// </summary>
    private readonly IModConfig _modConfig;

    /// <summary>
    ///     Provides access to the mod loader API.
    /// </summary>
    private readonly IModLoader _modLoader;

    /// <summary>
    ///     Entry point into the mod, instance that created this class.
    /// </summary>
    private readonly IMod _owner;

    private readonly WeakReference<IController>? _input;
    private IHook<DrillAnimationStart>? _drillStartHook;
    private IHook<DrillAnimationWait>? _drillWaitHook;
    private IHook<ErrantryAnimationWait>? _errantryWaitHook;
    private AnimationFinish? _animationFinish;
    private nint _drillMode;

    private CheckIfMonsterGrabbedAnItem? _itemfunc;
    private IHook<InitializeRuins2dData>? _itemhook;

    private Config.SkipAnimationSetting _skipDrillAnimation;
    private bool _skipItemFindAnimation;

    public Mod(ModContext context)
    {
        _modLoader = context.ModLoader;
        _hooks = context.Hooks;
        _logger = context.Logger;
        _owner = context.Owner;
        _modConfig = context.ModConfig;
        _skipDrillAnimation = context.Configuration.SkipDrill;
        _skipItemFindAnimation = context.Configuration.SkipItemFind;

        _modLoader.GetController<IHooks>().TryGetTarget(out var hooks);
        if (hooks == null)
        {
            _logger.WriteLine($"[{_modConfig.ModId}] Could not get hook controller.", Color.Red);
            return;
        }

        _input = _modLoader.GetController<IController>();
        hooks.AddHook<DrillAnimationStart>(OnDrillAnimationStart)
            .ContinueWith(result => _drillStartHook = result.Result);
        hooks.AddHook<DrillAnimationWait>(OnDrillAnimationWait)
            .ContinueWith(result => _drillWaitHook = result.Result);
        hooks.CreateWrapper<AnimationFinish>().ContinueWith(result => _animationFinish = result.Result);
        hooks.AddHook<ErrantryAnimationWait>(OnErrantryAnimationWait)
            .ContinueWith(result => _errantryWaitHook = result.Result);

        hooks.AddHook<InitializeRuins2dData>(ShouldSkipItemFind)
            .ContinueWith(result => { _itemhook = result.Result; });

        hooks.CreateWrapper<CheckIfMonsterGrabbedAnItem>().ContinueWith(result => _itemfunc = result.Result);
    }


    #region For Exports, Serialization etc.

#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider declaring as nullable.
    public Mod()
    {
    }
#pragma warning restore CS8618

    #endregion

    public override void ConfigurationUpdated(Config configuration)
    {
        _skipDrillAnimation = configuration.SkipDrill;
        _skipItemFindAnimation = configuration.SkipItemFind;
        _logger.WriteLine($"[{_modConfig.ModId}] Config Updated: Applying");
    }

    private void ShouldSkipItemFind(nint self)
    {
        // Call the original init function first
        _itemhook!.OriginalFunction.Invoke(self);

        // If we aren't trying to skip the animation, then early return
        if (!_skipItemFindAnimation) return;

        // Now call the function that actually "finds" the item or not based on the INT stat
        _itemfunc!.Invoke(self);

        // The number at offset 4 seems to relate to the monster's current animation state.
        // If we bump this to 0x0b, then the function will increment it to 0x0c and then it seems to complete early
        Memory.Instance.Write(nuint.Add((nuint)self, 4), 0x0b);
    }

    private int OnDrillAnimationStart(nint mode, nint child, nint context)
    {
        _drillMode = mode;
        return _drillStartHook!.OriginalFunction(mode, child, context);
    }

    private int OnDrillAnimationWait(nint mode, nint child, nint context)
    {
        if (mode == _drillMode && ShouldSkipDrill())
        {
            Memory.Instance.Read((nuint)context + 0x2C, out nint animation);
            Memory.Instance.Read((nuint)animation + 0x7C, out int finished);
            if (finished == 0) _animationFinish?.Invoke(animation);
        }

        var result = _drillWaitHook!.OriginalFunction(mode, child, context);
        // Zero means the animation ended and the state machine advanced
        if (result == 0 && mode == _drillMode) _drillMode = 0;
        return result;
    }

    private bool ShouldSkipDrill()
    {
        switch (_skipDrillAnimation)
        {
            case Config.SkipAnimationSetting.Auto:
                return true;
            case Config.SkipAnimationSetting.Manual:
                IController? controller = null;
                _input?.TryGetTarget(out controller);
                return controller != null && (controller.Current.Pressed & ButtonFlags.Triangle) != 0;
            default:
                return false;
        }
    }
    private int OnErrantryAnimationWait(nint mode, nint child, nint context)
    {   
        // Trigger only on auto skip mode
        if (_skipDrillAnimation == Config.SkipAnimationSetting.Auto)
        {
            // Something happens at 30 and 90 before the in game skip becomes available with button inputs, so setting this timer just to be safe
            Memory.Instance.Read((nuint)mode + 0x148, out int timer);
            if (timer >= 92)
            {
                Memory.Instance.Read((nuint)context + 0x2C, out nint animation);
                Memory.Instance.Read((nuint)animation + 0x7C, out int finished);
                if (finished == 0) _animationFinish?.Invoke(animation);
            }
        }
        return _errantryWaitHook!.OriginalFunction(mode, child, context);
    }
}
