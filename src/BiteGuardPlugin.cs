using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using HarmonyLib;

// ============================================================================
//  SurvivalLog.BiteGuard —— 防御免啃咬（精准版）v1.0.0
// ----------------------------------------------------------------------------
//  替代 SlDefenseMod 已移除的 nodevicebite（一刀切阻断 FindBiteableNearby，
//  导致门窗/电锯/尖刺/电网全被无视的过度拦截 bug）。
//
//  做法：Harmony prefix 拦截 TowerCombatManager.GetDeviceBiteDamage(int
//  zombieTypeId, int deviceConfigId) —— 这是丧尸啃咬「装置」伤害的唯一判定门
//  （反编译核实：v1.2.25264 @0x38C8F90，被 ApplyZombieBite 调用）。门窗不走这条
//  （门窗走 NotifyDoorWindowBitten，slot 8/9），所以本插件天然不影响门窗；要免
//  门窗啃咬请配合官方白名单或后续门窗专项。
//
//  对「勾选免啃咬」的装置配置 ID 恒返回 0（不掉血），其余装置照常按原版白名单
//  结算。每组一个开关 + 一个可编辑的 ID 列表，游戏加新装置也能手动补。
// ============================================================================

namespace SurvivalLog.ModShared
{
    [BepInPlugin(BiteGuardPlugin.Guid, BiteGuardPlugin.Name, BiteGuardPlugin.Version)]
    public sealed class BiteGuardPlugin : BasePlugin
    {
        public const string Guid = "com.slmod.biteguard";
        public const string Name = "BiteGuard";
        public const string Version = "1.0.0";

        internal static ManualLogSource Logger;

        // ---- 装置免啃咬开关 + 对应配置 ID 列表 ----
        internal static ConfigEntry<bool> NoSawBite;
        internal static ConfigEntry<string> SawIds;

        internal static ConfigEntry<bool> NoTurretBite;
        internal static ConfigEntry<string> TurretIds;

        internal static ConfigEntry<bool> NoAmmoBite;
        internal static ConfigEntry<string> AmmoIds;

        internal static ConfigEntry<bool> NoDoorBite;
        internal static ConfigEntry<string> DoorIds;

        internal static ConfigEntry<bool> Verbose;

        // 运行时生效的「免啃咬装置配置 ID」集合。
        internal static readonly HashSet<int> ProtectedIds = new HashSet<int>();

        // 门窗家具配置 ID 集合（由 DoorIds 解析；SlotType 8/9 门窗在补丁里另判）。
        internal static readonly HashSet<int> DoorWindowConfigIds = new HashSet<int>();

        public override void Load()
        {
            Logger = this.Log;

            var cb = this.Config;
            NoSawBite    = cb.Bind("Saw",    "NoBite", true,  "电锯（机械/高速/杀伤）免啃咬。");
            SawIds       = cb.Bind("Saw",    "Ids",     "36004,36010,36011", "电锯系列装置配置 ID（逗号分隔）。");

            NoTurretBite = cb.Bind("Turret", "NoBite", true,  "炮台（自动短弩/自动钉枪/自动枪）免啃咬。");
            TurretIds    = cb.Bind("Turret", "Ids",     "36012,36013,36014", "炮台系列装置配置 ID（逗号分隔）。");

            NoAmmoBite   = cb.Bind("Ammo",   "NoBite", true,  "弹药库（弹药箱）免啃咬。");
            AmmoIds      = cb.Bind("Ammo",   "Ids",     "36030", "弹药库装置配置 ID（逗号分隔）。");

            NoDoorBite   = cb.Bind("Door",   "NoBite", false, "门窗免啃咬（门窗不走 GetDeviceBiteDamage，此项仅占位/日志，实际需门窗专项）。");
            DoorIds      = cb.Bind("Door",   "Ids",     "", "门窗家具配置 ID（预留）。");

            Verbose      = cb.Bind("Debug",  "Verbose", false, "打印每次拦截明细。");

            RebuildProtected();
            RebuildDoorWindow();
            new Harmony(Guid).PatchAll();

            Logger.LogInfo("[BiteGuard] 已加载，免啃咬装置配置 ID：" +
                        (ProtectedIds.Count == 0 ? "(无)" : string.Join(",", ProtectedIds)));
            Logger.LogInfo("[BiteGuard] 门窗免啃咬：" + (NoDoorBite != null && NoDoorBite.Value ? "开启" : "关闭") +
                        "，门窗白名单 ID：" + (DoorWindowConfigIds.Count == 0 ? "(无，仅按 SlotType 8/9 判定)" : string.Join(",", DoorWindowConfigIds)));
        }

        // 重新解析 cfg，重建 ProtectedIds（cfg 改动后重启生效；此处也供热重载调用）。
        internal static void RebuildProtected()
        {
            ProtectedIds.Clear();
            if (NoSawBite != null && NoSawBite.Value)    AddIds(SawIds);
            if (NoTurretBite != null && NoTurretBite.Value) AddIds(TurretIds);
            if (NoAmmoBite != null && NoAmmoBite.Value)  AddIds(AmmoIds);
            if (NoDoorBite != null && NoDoorBite.Value)  AddIds(DoorIds);
        }

        // 重建门窗白名单（DoorIds）。
        internal static void RebuildDoorWindow()
        {
            DoorWindowConfigIds.Clear();
            if (NoDoorBite != null && NoDoorBite.Value) AddIds(DoorIds);
        }

        private static void AddIds(ConfigEntry<string> entry)
        {
            if (entry == null) return;
            string raw = entry.Value;
            if (string.IsNullOrWhiteSpace(raw)) return;
            foreach (string piece in raw.Split(','))
            {
                string t = piece.Trim();
                if (t.Length == 0) continue;
                if (int.TryParse(t, out int id)) ProtectedIds.Add(id);
            }
        }
    }

    // ------------------------------------------------------------------------
    //  核心补丁：拦截装置啃咬伤害判定门
    // ------------------------------------------------------------------------
    [HarmonyPatch(typeof(TowerCombatManager), "GetDeviceBiteDamage")]
    internal static class DeviceBiteDamagePatch
    {
        [HarmonyPrefix]
        private static bool Prefix(int __result, int deviceConfigId)
        {
            if (!BiteGuardPlugin.ProtectedIds.Contains(deviceConfigId))
            {
                return true; // 非保护装置，走原版
            }
            __result = 0;
            if (BiteGuardPlugin.Verbose != null && BiteGuardPlugin.Verbose.Value)
            {
                BiteGuardPlugin.Logger.LogInfo("[BiteGuard] 装置 " + deviceConfigId + " 免啃咬（伤害置 0）");
            }
            return false; // 跳过原版
        }
    }

    // ------------------------------------------------------------------------
    //  门窗专项补丁：拦截家具耐久伤害门，门窗（SlotType 8/9）免啃咬
    // ------------------------------------------------------------------------
    //  反编译核实（v1.2.25264，GameAssembly.dll）：
    //    FurnitureDurabilityComponent.TakeDamage(int damage, bool isRepair,
    //        string deathCauseKey, bool bypassShield)  Offset 0x322D530
    //    是家具（含门窗）耐久扣血的统一入口。门窗判定链：
    //      this(FurnitureDurabilityComponent).ownerInstanceId
    //        -> BattleLogicWorld.Instance._AgentManager.GetAgent(id) as Furniture
    //        -> Furniture.AgentConfigId（== Config_Furniture.ID，BaseAgent.Initialize
    //           @0x3342900 里 mov eax,[rbx+0x10]; mov [rdi+0x30],eax 核实）
    //        -> ConfigManager.Instance.Get_Config_Furniture(id).SlotType
    //    SlotType == 8（门）/ 9（窗）即门窗（IsPetRaidDoorWindow @0x32C4BB0 同判定）。
    //  门窗免啃咬开启时，对门窗家具的 TakeDamage 恒置 damage=0 并跳过原版。
    // ------------------------------------------------------------------------
    [HarmonyPatch(typeof(FurnitureDurabilityComponent), "TakeDamage")]
    internal static class DoorWindowBitePatch
    {
        [HarmonyPrefix]
        private static bool Prefix(FurnitureDurabilityComponent __instance, ref int damage)
        {
            if (BiteGuardPlugin.NoDoorBite == null || !BiteGuardPlugin.NoDoorBite.Value)
            {
                return true; // 门窗免啃咬未开启，走原版
            }

            // 白名单优先：DoorIds 里显式列出的家具配置 ID 也免啃咬
            // （ownerInstanceId -> Furniture.AgentConfigId）
            int configId = ResolveDoorWindowConfigId(__instance);
            if (configId <= 0)
            {
                return true; // 拿不到 owner，走原版（不误伤）
            }

            // 判定门窗：①SlotType 8/9（门/窗）②或 DoorIds 白名单显式列出
            bool isDoorWindow = DoorWindowHelper.IsDoorWindowConfig(configId);
            if (!isDoorWindow)
            {
                return true; // 非门窗家具，走原版
            }

            damage = 0;
            if (BiteGuardPlugin.Verbose != null && BiteGuardPlugin.Verbose.Value)
            {
                BiteGuardPlugin.Logger.LogInfo("[BiteGuard] 门窗家具 " + configId + " 免啃咬（伤害置 0）");
            }
            return false; // 跳过原版
        }

        // ownerInstanceId -> Furniture.AgentConfigId；拿不到返回 -1。
        private static int ResolveDoorWindowConfigId(FurnitureDurabilityComponent comp)
        {
            try
            {
                if (comp == null) return -1;
                long owner = comp.ownerInstanceId;
                if (owner <= 0) return -1;

                var world = BaseSingleton<BattleLogicWorld>.Instance;
                if (world == null || world._AgentManager == null) return -1;

                BaseAgent agent = world._AgentManager.GetAgent(owner);
                if (agent is Furniture furniture)
                {
                    return furniture.AgentConfigId;
                }
                return -1;
            }
            catch
            {
                return -1;
            }
        }
    }

    // 门窗判定辅助：ConfigManager.Get_Config_Furniture(configId).SlotType == 8/9，
    // 或 configId 在 DoorIds 白名单里。
    internal static class DoorWindowHelper
    {
        internal static bool IsDoorWindowConfig(int configId)
        {
            // 白名单显式命中
            if (BiteGuardPlugin.DoorWindowConfigIds.Contains(configId))
            {
                return true;
            }
            // SlotType 判定
            try
            {
                if (!BaseSingleton<ConfigManager>.IsInstanceCreated) return false;
                Config_Furniture cfg = BaseSingleton<ConfigManager>.Instance.Get_Config_Furniture(configId);
                if (cfg == null) return false;
                int slot = cfg.SlotType;
                return slot == 8 || slot == 9; // 8=门 9=窗
            }
            catch
            {
                return false;
            }
        }
    }
}
