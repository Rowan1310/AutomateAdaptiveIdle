
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using StardewModdingAPI;
using StardewValley;

namespace Rowan1310.AutomateAdaptiveIdle;

internal static class ChestStackMerger
{
    private static readonly BindingFlags InstanceFlags =
        BindingFlags.Instance |
        BindingFlags.Public |
        BindingFlags.NonPublic;

    internal static void MergeGroupContainers(
        object machineGroup,
        IMonitor? monitor
    )
    {
        try
        {
            PropertyInfo? containersProperty =
                machineGroup.GetType().GetProperty(
                    "Containers",
                    InstanceFlags
                );

            if (containersProperty?.GetValue(machineGroup)
                is not IEnumerable containers)
                return;

            HashSet<object> seenInventories =
                new(ReferenceEqualityComparer.Instance);

            int mergedStacks = 0;
            int movedItems = 0;

            foreach (object? container in containers)
            {
                if (container is null)
                    continue;

                Type containerType = container.GetType();

                // Junimo Chest tidak pernah menjadi target Auto Merge.
                PropertyInfo? junimoProperty =
                    containerType.GetProperty(
                        "IsJunimoChest",
                        InstanceFlags
                    );

                if (junimoProperty?.GetValue(container) is bool isJunimo
                    && isJunimo)
                    continue;

                PropertyInfo? inventoryProperty =
                    containerType.GetProperty(
                        "Inventory",
                        InstanceFlags
                    );

                if (inventoryProperty?.GetValue(container)
                    is not IList<Item?> inventory)
                    continue;

                PropertyInfo? inventoryIdProperty =
                    containerType.GetProperty(
                        "InventoryReferenceId",
                        InstanceFlags
                    );

                object inventoryId =
                    inventoryIdProperty?.GetValue(container)
                    ?? inventory;

                if (!seenInventories.Add(inventoryId))
                    continue;

                (int stacks, int items) =
                    MergeInventory(inventory);

                mergedStacks += stacks;
                movedItems += items;
            }

            if (mergedStacks > 0)
            {
                monitor?.Log(
                    $"Auto-merged {movedItems} item(s) across " +
                    $"{mergedStacks} stack(s) in an active Automate storage group.",
                    LogLevel.Trace
                );
            }
        }
        catch (Exception ex)
        {
            monitor?.Log(
                "Chest stack merge failed; Automate will continue normally.\n"
                + ex,
                LogLevel.Warn
            );
        }
    }

    private static (int MergedStacks, int MovedItems)
        MergeInventory(IList<Item?> inventory)
    {
        int mergedStacks = 0;
        int movedItems = 0;

        for (int targetIndex = 0;
             targetIndex < inventory.Count;
             targetIndex++)
        {
            Item? target = inventory[targetIndex];

            if (target is null)
                continue;

            int maxStack = target.maximumStackSize();

            if (maxStack <= 1 || target.Stack >= maxStack)
                continue;

            for (int sourceIndex = targetIndex + 1;
                 sourceIndex < inventory.Count;
                 sourceIndex++)
            {
                Item? source = inventory[sourceIndex];

                if (source is null || source.Stack <= 0)
                    continue;

                if (!target.canStackWith(source))
                    continue;

                int availableSpace = maxStack - target.Stack;

                if (availableSpace <= 0)
                    break;

                int amountToMove = Math.Min(
                    availableSpace,
                    source.Stack
                );

                if (amountToMove <= 0)
                    continue;

                target.Stack += amountToMove;
                source.Stack -= amountToMove;

                movedItems += amountToMove;
                mergedStacks++;

                if (source.Stack <= 0)
                    inventory[sourceIndex] = null;

                if (target.Stack >= maxStack)
                    break;
            }
        }

        return (mergedStacks, movedItems);
    }
}
