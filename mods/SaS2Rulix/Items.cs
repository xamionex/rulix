using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using LootHero.loot;
using ProjectMage;
using ProjectMage.player;
using ProjectMage.storage;

namespace Rulix
{
    /// <summary>The bag, salt, silver, level and save file of the main player in Salt and Sacrifice.</summary>
    internal static class Items
    {
        private const int Consumable = 3, Material = 4;
        private const long Most = 999999999999L;

        private delegate int AddCall(Player player, int loot, int count);
        private delegate void RemoveCall(PlayerEquipment equipment, int slot, int count);

        private static readonly AddCall Add = AccessTools.MethodDelegate<AddCall>(AccessTools.Method(typeof(Player), "AddItem", new[] { typeof(int), typeof(int) }));
        private static readonly RemoveCall Remove = AccessTools.MethodDelegate<RemoveCall>(AccessTools.Method(typeof(PlayerEquipment), "RemoveItem", new[] { typeof(int), typeof(int) }));

        private static Player Me { get { return PlayerMgr.player[0]; } }

        public static bool Exists(string item) { return LootCatalog.GetLootIdxOrNegative(item) >= 0; }

        public static string Title(string item)
        {
            int loot = LootCatalog.GetLootIdxOrNegative(item);
            var title = loot < 0 ? null : LootCatalog.lootDef[loot].title[Game1.language];
            return string.IsNullOrEmpty(title) ? item : title;
        }

        public static IEnumerable<string> AllNames() { return LootCatalog.lootDef.Where(l => !string.IsNullOrEmpty(l.name)).Select(l => l.name); }

        /// <summary>How many of each item the player has, with the ones in storage.</summary>
        public static Dictionary<string, int> Bag()
        {
            return Me.equipment.invItem.Where(i => i.count > 0 && i.lootIdx >= 0 && i.lootIdx < LootCatalog.lootDef.Count)
                .GroupBy(i => LootCatalog.lootDef[i.lootIdx].name).ToDictionary(g => g.Key, g => g.Sum(i => i.count));
        }

        public static void Give(string item, int count)
        {
            int loot = LootCatalog.GetLootIdxOrNegative(item);
            int type = LootCatalog.lootDef[loot].type;
            if (type == Consumable || type == Material) Add(Me, loot, count);
            else
                for (; count > 0; count--) Add(Me, loot, 1);
        }

        /// <summary>Things that the player wears or holds stay. Consumables can go from the quick slots.</summary>
        public static void Take(string item, int count)
        {
            int loot = LootCatalog.GetLootIdxOrNegative(item);
            var equipment = Me.equipment;
            bool consumable = LootCatalog.lootDef[loot].type == Consumable;
            for (int i = 0; i < equipment.invItem.Count && count > 0; i++)
            {
                if (equipment.invItem[i].lootIdx != loot || equipment.invItem[i].count <= 0 || !consumable && equipment.equippedItem.Contains(i)) continue;
                int part = Math.Min(count, equipment.invItem[i].count);
                Remove(equipment, i, part);
                count -= part;
            }
            equipment.UpdateAbilityItems(true);
        }

        public static double Salt { get { return Me.stats.xp; } }
        public static double Money { get { return Me.stats.silver; } }
        public static int Level { get { return Me.stats.level; } }

        public static void ChangeSalt(double by) { Me.stats.xp = Changed(Me.stats.xp, by); }
        public static void ChangeMoney(double by) { Me.stats.silver = Changed(Me.stats.silver, by); }

        private static long Changed(long now, double by) { return (long)Math.Max(0, Math.Min(Most, now + Math.Truncate(by))); }

        public static string SaveFile() { return Me.playerSaveList.activeDataIdx < 0 ? null : Path.Combine(StorageJob.GetSaveDir(), "dat" + Me.playerSaveList.activeDataIdx + ".slv"); }
    }
}
