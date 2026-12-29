# SurvivalLog.BiteGuard —— 防御免啃咬（精准版）

《生存日志》（SurvivalLog）v1.2.25264 的 BepInEx 6 IL2CPP 插件。
按装置配置 ID 精确控制丧尸啃咬伤害，替代旧的「一刀切」`nodevicebite`。

## 为什么需要它

旧版 `SlDefenseMod` 的 `nodevicebite` 直接拦截 `TowerCombatManager.FindBiteableNearby`，
让丧尸**完全无视**所有装置去啃玩家/门窗——结果电锯、炮台、弹药箱、门窗、尖刺、电网
全部被越过，过度拦截。

本插件改为拦截装置啃咬**伤害结算的唯一入口**：

```
TowerCombatManager.GetDeviceBiteDamage(int zombieTypeId, int deviceConfigId) -> int
```

（反编译核实：v1.2.25264，`GameAssembly.dll` @ `0x38C8F90`，被 `ApplyZombieBite` 调用。）

对勾选「免啃咬」的装置配置 ID 恒返回 `0`（不掉血），其余装置照常按原版白名单结算。

## 门窗免啃咬（专项）

门窗（门 slot 8 / 窗 slot 9）**不走** `GetDeviceBiteDamage` 这条伤害路径，
而是走 `NotifyDoorWindowBitten` → `FurnitureDurabilityComponent.TakeDamage`。
本插件为此单独拦截了 `FurnitureDurabilityComponent.TakeDamage`：

```
FurnitureDurabilityComponent.TakeDamage(int damage)   // prefix
```

判定逻辑：从 `__instance.ownerInstanceId` 找到 `Furniture`，取其 `AgentConfigId`，
再查 `Config_Furniture.SlotType`——凡 `SlotType == 8`（门）或 `9`（窗），
或出现在 `Door` 白名单里的配置 ID，伤害恒置 `0`（免啃咬），其余家具照常掉耐久。
判定不到 owner / 配置时一律放行原版，不误伤。

> 说明：门窗扣血是虚调用链（Zombie → NotifyDoorWindowBitten → TakeDamage），
> 没有单一的「装置伤害入口」可一刀切，故用 Harmony prefix 在 `TakeDamage` 上按家具类型精准拦截。

## 功能与默认配置

| 分组 | 开关 | 默认装置配置 ID |
|------|------|----------------|
| 电锯 Saw | `NoBite=true` | `36004,36010,36011`（机械/高速/杀伤电锯） |
| 炮台 Turret | `NoBite=true` | `36012,36013,36014`（自动短弩/自动钉枪/自动枪） |
| 弹药库 Ammo | `NoBite=true` | `36030`（弹药箱） |
| 门窗 Door | `NoBite=false` | 空（默认按 SlotType 8/9 自动判定，无需手填） |

配置文件：`BepInEx/config/com.slmod.biteguard.cfg`。每组开关可独立关掉，
`Ids` 可手动增删（游戏加新装置也能补）。`Debug/Verbose` 打开后打印每次拦截明细。

## 安装

1. 把 `SurvivalLog.BiteGuard.dll` 放进游戏的 `BepInEx/plugins/`。
2. 启动游戏，日志出现 `[BiteGuard] 已加载，免啃咬装置配置 ID：...` 即生效。
3. 想自定义，改 `BepInEx/config/com.slmod.biteguard.cfg` 后重启。

## 编译

需要 .NET SDK（net6.0）以及游戏目录下的 `BepInEx/core` 与 `BepInEx/interop` 引用程序集。

```powershell
cd src
dotnet build -c Release
# 产物：bin/Release/SurvivalLog.BiteGuard.dll
```

`BiteGuard.csproj` 里的 `GameDir` 默认指向 `E:\Games\SurvivalLog`，换机器时改这个属性即可。

## 版本

- v1.1.0 —— 新增门窗免啃咬专项：拦截 `FurnitureDurabilityComponent.TakeDamage`，
  按 `Config_Furniture.SlotType`（门=8 / 窗=9）或 `Door` 白名单精准置零。
- v1.0.0 —— 首个版本：电锯/炮台/弹药库免啃咬，门窗预留。
