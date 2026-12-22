# 移动能力的三个过渡点（含 1.6 游戏内实测记录）

**设计备忘，供 M2 试验。** M1 的清醒旁观开关只改变行为判定，正式 `MindExpansion_Core` 未修改角色移动能力或固化任何 M2 曲线。以下结果已在独立测试副本（RimWorld `1.6.4871 rev591` + Harmony `2.4.3.0` + RJW `6.1.2` + `MindExpansion_Core`）可见窗口、真实游戏 Tick 推进下对同一成年健康殖民者完成实机测定，原始逐阶段记录见 `Evidence/Moving-Live-1.6.txt`。

## 1　健康成年角色临界点实测矩阵（意识 100%）

测试对象基线：`Moving = 1.000`、`Consciousness = 1.000`、`Manipulation = 1.000`、`Talking = 1.000`、无伤病。

| 最终移动能力 | 原版 `CapableOf(Moving)` | 原版 `Downed` | 实测 `MoveSpeed` | 实测姿态与当前任务 | 游戏内实际表现记录 |
|---:|---|---|---:|---|---|
| 100% | `True` | `False` | `4.600` | `Standing` / `Goto` | 正常寻路行走（60 ticks 走过 5 格） |
| 25% | `True` | `False` | `1.150` | `Standing` / `Goto` | 仍可正常寻路、穿门与接近设施，不倒地（180 ticks 走过 3 格） |
| 16% | `True` | `False` | `0.736` | `Standing` / `Goto` | 紧贴倒地线的最低可行走值（240 ticks 走过 5 格）；无伤病缓冲余量 |
| 15% | `False` | `True` | `0.690` | `LayingMask` / `Wait_Downed` | **行走中途由 16% 切至 15% 的当刻立即倒地**，原 `Goto` 被原版中断并转入 `Wait_Downed`，满足同伴救援条件（`Downed && !InBed`）；倒地期间羞耻想法（`-12`）与心智独白仍正常结算 |
| 14% | `False` | `True` | `0.644` | `LayingMask` / `Wait_Downed` | 保持倒地与 `Wait_Downed`，跨越 `15% → 14%` 无重复状态异常 |
| 0% | `False` | `True` | `0.150` | `LayingMask` / `Wait_Downed` | `Consciousness = 1.000`、`CanBeAwake = True`、`Manipulation = 1.000`、`Talking = 1.000`；开启 `LucidObserver` 不报错且不会取消原版倒地 |

### 15% 与 0% 的原版实测异同
- **相同点**：在仅降低 `Moving` 时，**15% 与 0% 的原版实际行为完全一致**——均判定 `CapableOf(Moving) == False`、立即进入 `Downed == True` 与 `Wait_Downed` 躺姿、等待同伴救援，且 `Manipulation`（`1.000`）与 `Talking`（`1.000`）均未自动归零。
- **差异点**：仅面板 `Moving` 读数（`15%` vs `0%`）与面板 `MoveSpeed` 理论值（`0.690` vs 原版保底 `0.150`）不同，因角色已倒地，该移速差在游戏内不产生实际移动差异。若 M2/M3 需要让两节点体验有别，须在操作/语言能力或专属状态上另作区分（M1 未固化任何参数）。

## 2　逆序恢复、叠加伤病与意识联动实测发现

1. **逆序自动起身（`0% → 14% → 15% → 16% → 25% → 100%`）**：
   - 从 `0%` 升至 `14%`、`15%` 时角色**维持倒地**（`Downed == True`，因 `CapableOf` 要求严格大于 `0.15`）。
   - 从 `15%` 升至 **`16%` 的当刻原版自动解除倒地**（`Downed == False`、`Posture = Standing`），角色立即恢复自主漫步及强制 `Goto` 寻路位移（240 ticks 走过 2 格），随后升回 `25%`、`100%` 全程平滑恢复。
2. **`16%` 叠加轻伤无安全余量**：
   - 在 `16%`（`Moving = 0.160`，站立行走中）对单侧腿部施加 `6.0` 轻微挫伤（`Bruise`），最终 `Moving` 即跌至 `0.140`（`≤ 0.15`）并立刻触发 `Downed == True`。若 M2 某阶段设计目标是“迟缓但保持站立/缓慢移动”，不宜将 `Moving` 倍率压在 `16%` 临界线附近（或应改调 `MoveSpeed` 属性偏移/倍率而保留安全 `Moving` 能力）。
3. **关键联动预警：原版 `Consciousness` 会直接乘算 `Moving`**：
   - 实测仅将 `Consciousness` 设为 `35%`（不挂任何 `Moving` 修正）时，`CanBeAwake == True`、`Downed == False`，但原版 `PawnCapacityWorker_Moving` 已将 `Moving` 同步压至 **`0.350`**（`MoveSpeed = 1.610`，`Manipulation = 0.350`，`Talking = 0.350`）。
   - 在 `Consciousness = 35%` 基础上再叠加 `Moving postFactor = 0.25`，两者相乘使最终 `Moving` 跌至 **`0.090`（9%）**，尽管意识保持清醒（`CanBeAwake == True`），角色依然因 `Moving ≤ 0.15` 立即倒地（`Downed == True`）。**M2 设计若同时下调意识与移动，切勿对两者同时施加独立低倍率 `postFactor`。**
4. **独立原版伤病昏迷不受影响**：
   - 在开启 `IsLucidObserver = True` 的成年角色身上施加原版麻醉（`Anesthetic`，`Severity = 1.00`），实测 `Consciousness = 0.010`（`< 0.30`）、`CanBeAwake = False`、`Downed = True`，证明 `MindExpansion_Core` 与清醒旁观状态不会掩盖或取消原版伤病引起的昏迷和倒地。
