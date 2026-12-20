
using System;
using StardewValley;

namespace Rowan1310.AutomateAdaptiveIdle;

public interface IDeluxeGrabberFixApi
{
    event Action<Item, GameLocation> OnItemGrabbed;
}
