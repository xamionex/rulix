using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using LootEdit;
using LootEdit.loot;
using ProjectTower;
using ProjectTower.gamestate;
using ProjectTower.menu;
using ProjectTower.player;
using ProjectTower.storage;

namespace Rulix
{
    /// <summary>The bag, salt, gold, level and save file of the main player in Salt and Sanctuary.</summary>
    internal static class Items
    {
        private const int Consumables = LootCatalog.CATEGORY_CONSUMABLE, Materials = LootCatalog.CATEGORY_MATERIALS;

        private delegate int AddCall(PlayerInv inventory, InvLoot loot, bool autoSelect, int count);
        private delegate bool HasRoomCall(PlayerInv inventory, InvLoot loot, int count);
        private delegate bool IsEquippedCall(CharEquipment equipment, int slot);

        private static readonly AddCall Add = AccessTools.MethodDelegate<AddCall>(AccessTools.Method(typeof(PlayerInv), "Add", new[] { typeof(InvLoot), typeof(bool), typeof(int) }));
        private static readonly HasRoomCall HasRoom = AccessTools.MethodDelegate<HasRoomCall>(AccessTools.Method(typeof(PlayerInv), "HasRoom"));
        private static readonly IsEquippedCall IsEquipped = AccessTools.MethodDelegate<IsEquippedCall>(AccessTools.Method(typeof(CharEquipment), "IsEquippedLoot"));
        private static readonly Func<string> SaveFolder = AccessTools.MethodDelegate<Func<string>>(AccessTools.Method(typeof(StorageJob), "GetSaveDir"));

        private static Player Me { get { return GameStateManager.GetMainPlayer(); } }

        private static LootDef Find(string item) { return LootCatalog.category.SelectMany(c => c.loot).FirstOrDefault(l => l != null && l.name == item); }

        public static bool Exists(string item) { return Find(item) != null; }

        public static string Title(string item)
        {
            var titles = Find(item)?.title;
            var title = titles == null ? null : titles[Game1.language];
            return string.IsNullOrEmpty(title) ? item : title;
        }

        public static IEnumerable<string> AllNames() { return LootCatalog.category.SelectMany(c => c.loot).Where(l => l != null && !string.IsNullOrEmpty(l.name)).Select(l => l.name); }

        /// <summary>How many of each item the player has.</summary>
        public static Dictionary<string, int> Bag()
        {
            return Me.playerInv.inventory.Where(i => i != null && i.catalogIdx > -1).GroupBy(i => i.name).ToDictionary(g => g.Key, g => g.Sum(i => Math.Max(0, i.count)));
        }

        /// <summary>What doesn't fit in the bag is left out, like in the shops.</summary>
        public static void Give(string item, int count)
        {
            var player = Me;
            var loot = new InvLoot();
            loot.InitFromName(item);
            bool stacks = loot.category == Consumables || loot.category == Materials;
            while (stacks && count > 0 && !HasRoom(player.playerInv, loot, count)) count--;
            int given = 0, slot = -1;
            for (int left = stacks ? Math.Min(1, count) : count; left > 0; left--)
            {
                int added = Add(player.playerInv, loot, true, stacks ? count : 1);
                if (added < 0) break;
                slot = added;
                given += stacks ? count : 1;
            }
            if (given == 0) return;
            if (player.pickup == null)
            {
                player.pickup = new List<Player.PlayerPickup>();
                player.pickupFrame = 3f;
            }
            player.AddPickup(slot, loot.category, loot.catalogIdx, given);
        }

        /// <summary>Things that the player wears or holds stay. Consumables can go from the quick slots.</summary>
        public static void Take(string item, int count)
        {
            var inventory = Me.playerInv.inventory;
            var character = Api.Player;
            for (int i = 0; i < inventory.Length; i++)
            {
                var consumable = inventory[i] != null && inventory[i].category == Consumables;
                while (count > 0 && inventory[i] != null && inventory[i].name == item && inventory[i].count > 0 && (consumable || !IsEquipped(character.equipment, i)))
                {
                    count--;
                    if (consumable) Me.playerInv.RemoveConsumable(i, character, false);
                    else if (--inventory[i].count <= 0) inventory[i] = null;
                }
            }
            Me.playerInv.RefreshEquipped();
        }

        public static double Salt { get { return Me.salt; } }
        public static double Money { get { return Me.gold; } }
        public static int Level { get { return Me.stats.level; } }

        public static void ChangeSalt(double by)
        {
            int amount = Change(Me.salt, by);
            Me.salt += amount;
            if (amount <= 0) return;
            Me.drawSaltAdd = amount;
            Me.drawSaltAddFrame = 3f;
        }

        public static void ChangeMoney(double by)
        {
            int amount = Change(Me.gold, by);
            Me.gold += amount;
            if (amount <= 0) return;
            Me.drawGoldAdd = amount;
            Me.drawGoldAddFrame = 3f;
        }

        /// <summary>The change that keeps the total between zero and what the game can hold.</summary>
        private static int Change(int now, double by) { return (int)(Math.Max(0, Math.Min(int.MaxValue / 2, now + Math.Truncate(by))) - now); }

        public static string SaveFile() { return Me.dataIdx < 0 ? null : Path.Combine(SaveFolder(), "dat" + Me.dataIdx + ".slv"); }
    }
}
