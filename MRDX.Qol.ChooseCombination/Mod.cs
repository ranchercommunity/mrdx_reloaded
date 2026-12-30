using System.Diagnostics;
using System.Drawing;
using MRDX.Base.Mod.Interfaces;
using MRDX.Qol.ChooseCombination.Template;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X86;
using Reloaded.Memory.Sources;
using Reloaded.Mod.Interfaces;
using CallingConventions = Reloaded.Hooks.Definitions.X86.CallingConventions;
using Reloaded.Hooks.Definitions.Enums;
using System.Runtime.InteropServices;

namespace MRDX.Qol.ChooseCombination;

/// <summary>
///     Your mod logic goes here.
/// </summary>
public class Mod : ModBase // <= Do not Remove.
{			
    // MF2.exe+119FB0 creates the table of possible combinations
    [HookDef(BaseGame.Mr2, Region.Us,
        "55 8B EC 83 E4 F8 81 EC BC 08 00 00 A1 ?? ?? ?? ?? 33 C4 89 84 24 ?? ?? ?? ?? 53 56 57 8B F9 89 7C 24 10 80 BF 7B 01 00 00 07")]
    [Function(CallingConventions.MicrosoftThiscall)]
    public delegate void DrawCombinationList(nint self);

    [HookDef(BaseGame.Mr2, Region.Us, "55 8B EC 81 EC D0 00 00 00 A1 ?? ?? ?? ?? 33 C5 89 45 ?? A1 ?? ?? ?? ?? 56" )]
    [Function(CallingConventions.Fastcall)]
    public delegate void CombinationListAddress (nuint self);

    // Selected combination result is stored here (main, sub, percent chance). Changing the values here will change the outcome
    [HookDef(BaseGame.Mr2, Region.Us, "53 56 8B D9 33 F6 57 8D BB ?? ?? ?? ??" )]
    [Function(CallingConventions.Fastcall)]
    public delegate void SelectedResult (nuint self);
	
	[HookDef(BaseGame.Mr2, Region.Us,
    "55 8B EC 6A FF 68 ?? ?? ?? ?? 64 A1 00 00 00 00 50 83 EC 20 56 A1 ?? ?? ?? ?? 33 C5 50 8D 45 F4 64 A3 00 00 00 00 8B F1 8B 45 08 56 C7 45 D8 01 00 00 00 89 45 DC")]
    [Function(CallingConventions.MicrosoftThiscall)]
    public delegate void PlaySound(nint self, int soundId, int unused1, int unused2);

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
	private IHook<DrawCombinationList>? _listHook;
    private IHook<DrawTextToScreen>? _textHook;
    private IHook<CombinationListAddress> _listAddress;
    private IHook<SelectedResult> _resultHook;
    private PlaySound? _playSound;
	private bool _drawingList;
    private nuint _combinationListAddress;
    private int _selectedIndex = -1;
    private int _page = -1;
    private bool _highlightResult;
    private nint _dimTextColor;
    private bool _playMoveSound;
    public static nuint _address_game;
    private nint _soundManager;

    public Mod(ModContext context)
    {
        _modLoader = context.ModLoader;
        _hooks = context.Hooks;
        _logger = context.Logger;
        _owner = context.Owner;
        _modConfig = context.ModConfig;
        _highlightResult = context.Configuration.HighlightResult;
        _playMoveSound = context.Configuration.PlayMoveSound;
        
        var thisProcess = Process.GetCurrentProcess();
        var module = thisProcess.MainModule!;
        var exeBaseAddress = module.BaseAddress.ToInt64();
        _address_game = (nuint) exeBaseAddress;

        _modLoader.GetController<IHooks>().TryGetTarget(out var hooks);
        if (hooks == null)
        {
            _logger.WriteLine($"[{_modConfig.ModId}] Could not get hook controller.", Color.Red);
            return;
        }

        _input = _modLoader.GetController<IController>();
        hooks.AddHook<CombinationListAddress>( GetCombinationListAddress )
            .ContinueWith( result => _listAddress = result.Result );
        hooks.AddHook<SelectedResult>(ForceOutcome)
            .ContinueWith(result => _resultHook = result.Result);
        hooks.AddHook<DrawCombinationList>(ListCombination)
            .ContinueWith(result => _listHook = result.Result);
		hooks.AddHook<DrawTextToScreen>(DrawBreedText)
            .ContinueWith(result => _textHook = result.Result);
        hooks.CreateWrapper<PlaySound>()
            .ContinueWith(result => _playSound = result.Result);

        // Allocate memory for dim text color and set its value (for color pointer in DrawBreedText)
        _dimTextColor = Marshal.AllocHGlobal(4);
            Marshal.WriteInt32(_dimTextColor, 0x606060);

        // Get sound manager address
        _soundManager = (nint)(_address_game + 0x01D04CCC);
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
        _highlightResult = configuration.HighlightResult;
        _playMoveSound = configuration.PlayMoveSound;
    }
	private void ListCombination(nint self)
	{   
        var previousSelection = _selectedIndex;
        CheckSelection(self);

        // Check if left or right buttons are pressed
        IController? controller = null;
        _input?.TryGetTarget(out controller);
        if (controller != null && (controller.Current.Pressed & ButtonFlags.DpadLeft) != 0)
        {
            MoveSelection(-1); // Move up the list
        }
        if (controller != null && (controller.Current.Pressed & ButtonFlags.DpadRight) != 0)
        {
            MoveSelection(1); // Move down the list
        }

        // Check if mouse is clicked
        Memory.Instance.Read( (nuint.Add(_address_game, 0x1D0314C)), out byte mouseFlag);
        if ( (mouseFlag & 4) != 0)
        {   
            // Get x and y coordinates of the mouse click
            byte[] mouseX = new byte[ 2 ];
            byte[] mouseY = new byte[ 2 ];
            Memory.Instance.ReadRaw( nuint.Add(_address_game, 0x1D03150), out mouseX, 2);
            Memory.Instance.ReadRaw( nuint.Add(_address_game, 0x1D03152), out mouseY, 2);
            int x = mouseX[ 0 ] + (mouseX[ 1 ] << 8);
            int y = mouseY[ 0 ] + (mouseY[ 1 ] << 8);
            // Make sure coordinates are in range of combination list
            if (x>=147 && x<=304 && y>=22 && y<=144)
            {
                // Make sure page arrow is not clicked
                if (!(y>=72 && y<=112 && ((x<=156 && _page==1) || (x>=290 && _page==0))))
                {
                    // Select combination based on mouse click position
                    var row = (y - 22) / 18;
                    if (row > 6) { row = 6; }
                    var index = _page * 7 + row;
                    if (_selectedIndex!=index && ValidSelection(index))
                    {
                        if (_playMoveSound)
                        {
                            _playSound?.Invoke(_soundManager, 0, 0, 0);
                        }
                        _selectedIndex = index;
                        LogSelectedResult();
                    }
                }

            }
        }

        // Mark that the list is being drawn, so the DrawBreedText function applies custom coloring to the list items
        _drawingList = true;
        try
        {
            _listHook!.OriginalFunction(self);
        }
        finally
        {
            _drawingList = false;
        }
	}

    private void CheckSelection(nint self)
    {   
        Memory.Instance.Read( (nuint) self + 0x194, out byte page );
        // If page has not changed, check if the current selection is valid, so if _selectedIndex=-1, it will try to select a valid result on the current page
        if (_page == page && ValidSelection(_selectedIndex)) return;

        // If the page has changed, select the 1st combination on the page (each page has 7 combinations, page starts at 0 and first selection is 0)
        _page = page;
        if (ValidSelection(_page * 7))
        {
            _selectedIndex = _page * 7;
            LogSelectedResult();
        }
        else
        {
            _selectedIndex = -1;
            LogSelectedResult();
        }
    }

    private bool ValidSelection(int selection)
    {
        if (selection>=0)
        {   
            // Check if selection is valid by checking if the percent chance of that result is greater than 0
            var cAddr = _combinationListAddress + ( (nuint) selection * 12 );
            Memory.Instance.Read( cAddr + 0x8, out byte cChance );
            return cChance > 0;
        }
        return false;
    }

    private void MoveSelection(int direction)
    {
        if (_selectedIndex < 0) return;
        // Each page has 7 results
        var row = _selectedIndex % 7;
        for (var i = 0; i < 7; i++)
        {
            // Move down or up the list
            row += direction;
            // Don't allow the row to go past the top or bottom of the list
            if (row >=0 && row < 7)
            {
                var nextIndex = _page * 7 + row;
                if (ValidSelection(nextIndex))
                {
                    if (_playMoveSound)
                    {
                        _playSound?.Invoke(_soundManager, 0, 0, 0);
                    }
                    _selectedIndex = nextIndex;
                    LogSelectedResult();
                    return;
                }
            }
        }
    }

    private int DrawBreedText(uint x, ushort y, nint textPtr, int textParams, nint colorPtr)
    {   
        if (_highlightResult)
        {
            // List renderer at MF2.exe+119FB0
            // At MF2.exe+11A169, x = 12 for each result name
            // At MF2.exe+11A16E, it calculates y = -99 + 18 × row, where row is 0–6.
            var rowY = (short)y + 99;
            if (_drawingList && x == 12 && rowY >= 0 && rowY % 18 == 0 && rowY / 18 < 7)
            {
                // Dim every color except for the selected one
                if (_selectedIndex != _page * 7 + rowY / 18)
                    colorPtr = _dimTextColor;
            }
        }

        return _textHook!.OriginalFunction(x, y, textPtr, textParams, colorPtr);
    }

    private void GetCombinationListAddress ( nuint self ) {
        _combinationListAddress = self + 0x94 - 0x8;
        _listAddress!.OriginalFunction( self );
        
        // Reset selected result when combination list is made
        _selectedIndex = -1;
    }
    private void ForceOutcome ( nuint self ) {
        if (_selectedIndex>=0)
        {
            var cAddr = _combinationListAddress + ( (nuint) _selectedIndex * 12 );
            Memory.Instance.Read( cAddr + 0x8, out byte cChance );
            // Combination is valid if chance > 0
            if (cChance > 0)
            {   
                Memory.Instance.Read( cAddr, out byte cMain );
                Memory.Instance.Read( cAddr + 0x4, out byte cSub );
                // Write main, sub, and percent chance to memory and the game will use it for calculations
                Memory.Instance.Write( self + 0x14c, cMain );
                Memory.Instance.Write( self + 0x150, cSub );
                Memory.Instance.Write( self + 0x178, cChance );
                return;
            }
        }

        // Run the original result function if no valid combination was selected
        _resultHook!.OriginalFunction( self );
        return;
    }

    private void LogSelectedResult()
    {
        if (_selectedIndex >= 0)
        {
            var cAddr = _combinationListAddress + ( (nuint) _selectedIndex * 12 );
            Memory.Instance.Read( cAddr, out byte cMain );
            Memory.Instance.Read( cAddr + 0x4, out byte cSub );
            var mainBreed = GetBreedName(cMain);
            var subBreed = GetBreedName(cSub);
            _logger.WriteLine($"Selected result: {mainBreed} / {subBreed}");
        }
        else 
        {
            _logger.WriteLine("No result selected");
        }
    }
    private string GetBreedName(int id)
	{
		switch (id)
		{
			case 0: return "Pixie";
			case 1: return "Dragon";
			case 2: return "Centaur";
			case 3: return "ColorPandora";
			case 4: return "Beaclon";
			case 5: return "Henger";
			case 6: return "Wracky";
			case 7: return "Golem";
			case 8: return "Zuum";
			case 9: return "Durahan";
			case 10: return "Arrow Head";
			case 11: return "Tiger";
			case 12: return "Hopper";
			case 13: return "Hare";
			case 14: return "Baku";
			case 15: return "Gali";
			case 16: return "Kato";
			case 17: return "Zilla";
			case 18: return "Bajarl";
			case 19: return "Mew";
			case 20: return "Phoenix";
			case 21: return "Ghost";
			case 22: return "Metalner";
			case 23: return "Suezo";
			case 24: return "Jill";
			case 25: return "Mocchi";
			case 26: return "Joker";
			case 27: return "Gaboo";
			case 28: return "Jell";
			case 29: return "Undine";
			case 30: return "Niton";
			case 31: return "Mock";
			case 32: return "Ducken";
			case 33: return "Plant";
			case 34: return "Monol";
			case 35: return "Ape";
			case 36: return "Worm";
			case 37: return "Naga";
			default: return "???";
		}
	}
}
