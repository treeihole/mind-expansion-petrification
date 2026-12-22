using System;
using System.Collections.Generic;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;

namespace ASFR.Smoke
{
    /// <summary>
    /// Interactive in-game V2 curve & bottom-up visual solidification demo window.
    /// Allows smooth 0%~100% scrubbing, auto-sweep playback, material/rotation/subject
    /// switching, and real-time capacity readout against the live RimWorld pawn.
    /// </summary>
    public class Dialog_AsfrV2Demo : Window
    {
        private readonly Pawn humanPawn;
        private readonly Pawn animalPawn;
        private bool useAnimal;
        private float progress = 0.40f;
        private bool autoPlaying;
        private int autoDirection = 1;
        private float autoSpeed = 0.18f;
        private int materialIndex;
        private static readonly string[] MaterialDefs =
        {
            "MEASFR_Marble",
            "MEASFR_Steel",
            "MEASFR_Jade",
            "MEASFR_Gold",
            "MEASFR_Granite"
        };
        private static readonly string[] MaterialLabels =
        {
            "大理石",
            "钢铁",
            "玉石",
            "黄金",
            "花岗岩"
        };

        private static readonly Color BgChart = new Color(0.08f, 0.09f, 0.11f, 0.96f);
        private static readonly Color GridLine = new Color(0.32f, 0.35f, 0.40f, 0.45f);
        private static readonly Color DownedLine = new Color(0.75f, 0.75f, 0.78f, 0.55f);
        private static readonly Color MovingColor = new Color(0.24f, 0.55f, 0.98f, 1f);
        private static readonly Color ManipColor = new Color(0.96f, 0.54f, 0.22f, 1f);
        private static readonly Color TalkColor = new Color(0.26f, 0.80f, 0.44f, 1f);
        private static readonly Color PainColor = new Color(0.68f, 0.52f, 0.95f, 0.90f);
        private static readonly Color CursorColor = new Color(0.95f, 0.95f, 0.98f, 0.75f);

        public override Vector2 InitialSize => new Vector2(640f, 520f);

        public Dialog_AsfrV2Demo(Pawn humanPawn, Pawn animalPawn)
        {
            this.humanPawn = humanPawn;
            this.animalPawn = animalPawn;
            doCloseX = true;
            draggable = true;
            preventCameraMotion = false;
            absorbInputAroundWindow = false;
            forcePause = false;
            closeOnClickedOutside = false;
            closeOnCancel = false;
        }

        protected override void SetInitialSizeAndPosition()
        {
            base.SetInitialSizeAndPosition();
            float x = Mathf.Max(20f, UI.screenWidth - windowRect.width - 28f);
            float y = Mathf.Max(40f, (UI.screenHeight - windowRect.height) * 0.5f);
            windowRect = new Rect(x, y, windowRect.width, windowRect.height);
        }

        private Pawn ActivePawn => (useAnimal && animalPawn != null && !animalPawn.Destroyed)
            ? animalPawn
            : humanPawn;

        public override void WindowUpdate()
        {
            base.WindowUpdate();
            if (autoPlaying)
            {
                float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
                progress += autoDirection * autoSpeed * dt;
                if (progress >= 0.99f)
                {
                    progress = 0.99f;
                    autoDirection = -1;
                }
                else if (progress <= 0.01f)
                {
                    progress = 0.01f;
                    autoDirection = 1;
                }

                ApplyProgressToActivePawn();
            }
        }

        public override void DoWindowContents(Rect inRect)
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(inRect.x, inRect.y, inRect.width - 30f, 30f), "固化能力曲线 V2 · 实时贴图演示");
            Text.Font = GameFont.Small;

            float curY = inRect.y + 32f;
            GUI.color = new Color(0.80f, 0.83f, 0.88f);
            Widgets.Label(new Rect(inRect.x, curY, inRect.width, 22f),
                "拖动滑块或点击自动演示，左侧实时观察角色从脚到头的覆盖与能力曲线同步变化。");
            GUI.color = Color.white;
            curY += 26f;

            AsfrV2CurveSample snap = AsfrV2CurveRules.Evaluate(progress);
            Pawn pawn = ActivePawn;
            float liveMov = pawn != null && pawn.health != null ? pawn.health.capacities.GetLevel(PawnCapacityDefOf.Moving) : snap.MovingFactor;
            float liveMan = pawn != null && pawn.health != null ? pawn.health.capacities.GetLevel(PawnCapacityDefOf.Manipulation) : snap.ManipulationFactor;
            float liveTalk = pawn != null && pawn.health != null ? pawn.health.capacities.GetLevel(PawnCapacityDefOf.Talking) : snap.TalkingFactor;
            bool liveDowned = pawn != null && pawn.Downed;

            DrawLegend(new Rect(inRect.x, curY, inRect.width, 22f), snap);
            curY += 24f;

            Rect chartRect = new Rect(inRect.x, curY, inRect.width, 195f);
            DrawCurveChart(chartRect, progress, snap);
            curY += 204f;

            Rect sliderLabelRect = new Rect(inRect.x, curY, 160f, 22f);
            Widgets.Label(sliderLabelRect, $"固化程度：{progress * 100f:0.0}%");
            Rect liveReadoutRect = new Rect(inRect.x + 165f, curY, inRect.width - 165f, 22f);
            Text.Anchor = TextAnchor.MiddleRight;
            GUI.color = liveDowned ? new Color(1f, 0.45f, 0.45f) : new Color(0.55f, 0.95f, 0.65f);
            Widgets.Label(liveReadoutRect,
                $"实测：移动 {liveMov * 100f:0}% | 操作 {liveMan * 100f:0}% | 交谈 {liveTalk * 100f:0}% | {(liveDowned ? "已倒地" : "站立")}");
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            curY += 22f;

            float newProg = Widgets.HorizontalSlider(
                new Rect(inRect.x, curY, inRect.width, 22f),
                progress,
                0f,
                0.99f,
                middleAlignment: false);
            if (Mathf.Abs(newProg - progress) > 0.0005f)
            {
                autoPlaying = false;
                progress = newProg;
                ApplyProgressToActivePawn();
            }
            curY += 26f;

            float[] presets = { 0f, 0.20f, 0.40f, 0.60f, 0.70f, 0.71f, 0.80f, 0.90f, 0.99f };
            float btnW = (inRect.width - (presets.Length - 1) * 4f) / presets.Length;
            for (int i = 0; i < presets.Length; i++)
            {
                Rect br = new Rect(inRect.x + i * (btnW + 4f), curY, btnW, 24f);
                if (Widgets.ButtonText(br, $"{presets[i] * 100f:0}%"))
                {
                    autoPlaying = false;
                    progress = presets[i];
                    ApplyProgressToActivePawn();
                }
            }
            curY += 30f;

            float colW = (inRect.width - 16f) / 5f;
            if (Widgets.ButtonText(new Rect(inRect.x, curY, colW, 26f), autoPlaying ? "暂停演示" : "自动演示"))
            {
                autoPlaying = !autoPlaying;
            }
            if (Widgets.ButtonText(new Rect(inRect.x + (colW + 4f), curY, colW, 26f), $"速度 {autoSpeed / 0.18f:0.0}x"))
            {
                autoSpeed = autoSpeed < 0.12f ? 0.18f : (autoSpeed < 0.25f ? 0.36f : 0.09f);
            }
            if (Widgets.ButtonText(new Rect(inRect.x + 2 * (colW + 4f), curY, colW, 26f), useAnimal ? "对象：奶牛" : "对象：人形"))
            {
                useAnimal = !useAnimal;
                ApplyProgressToActivePawn();
                FocusCameraOnActive();
            }
            if (Widgets.ButtonText(new Rect(inRect.x + 3 * (colW + 4f), curY, colW, 26f), $"材质：{MaterialLabels[materialIndex]}"))
            {
                materialIndex = (materialIndex + 1) % MaterialDefs.Length;
                ApplyProgressToActivePawn();
            }
            if (Widgets.ButtonText(new Rect(inRect.x + 4 * (colW + 4f), curY, colW, 26f), "镜头居中"))
            {
                FocusCameraOnActive();
            }
            curY += 32f;

            Widgets.Label(new Rect(inRect.x, curY + 2f, 76f, 24f), "角色朝向：");
            Rot4[] rots = { Rot4.South, Rot4.East, Rot4.North, Rot4.West };
            string[] rotNames = { "南 (正面)", "东 (右侧)", "北 (背面)", "西 (左侧)" };
            float rBtnW = (inRect.width - 80f - 12f) / 4f;
            for (int i = 0; i < 4; i++)
            {
                if (Widgets.ButtonText(new Rect(inRect.x + 80f + i * (rBtnW + 4f), curY, rBtnW, 24f), rotNames[i]))
                {
                    if (pawn != null)
                    {
                        pawn.Rotation = rots[i];
                    }
                }
            }
            curY += 32f;

            GUI.color = new Color(0.82f, 0.86f, 0.92f);
            Widgets.Label(new Rect(inRect.x, curY, 175f, 22f), $"脚底起点裁切：{Patch_AsfrProgressOverlay.HumanBodyBottomTrim:0.00}");
            Patch_AsfrProgressOverlay.HumanBodyBottomTrim = Widgets.HorizontalSlider(
                new Rect(inRect.x + 178f, curY + 4f, 155f, 18f),
                Patch_AsfrProgressOverlay.HumanBodyBottomTrim,
                0.05f,
                0.45f);
            Widgets.Label(new Rect(inRect.x + 345f, curY, 150f, 22f), $"头顶终点：{Patch_AsfrProgressOverlay.HumanHeadTopTrim:0.00}");
            Patch_AsfrProgressOverlay.HumanHeadTopTrim = Widgets.HorizontalSlider(
                new Rect(inRect.x + 495f, curY + 4f, inRect.width - 495f, 18f),
                Patch_AsfrProgressOverlay.HumanHeadTopTrim,
                0.50f,
                0.90f);
            GUI.color = Color.white;
        }

        private void DrawLegend(Rect rect, AsfrV2CurveSample snap)
        {
            float x = rect.x;
            DrawLegendItem(ref x, rect.y, MovingColor, $"移动 {snap.MovingFactor * 100f:0.0}%");
            DrawLegendItem(ref x, rect.y, ManipColor, $"操作 {snap.ManipulationFactor * 100f:0.0}%");
            DrawLegendItem(ref x, rect.y, TalkColor, $"交谈 {snap.TalkingFactor * 100f:0.0}%");
            DrawLegendItem(ref x, rect.y, PainColor, $"痛觉保留 {snap.PainFactor * 100f:0.0}%");
        }

        private static void DrawLegendItem(ref float x, float y, Color c, string label)
        {
            Widgets.DrawBoxSolid(new Rect(x, y + 5f, 10f, 10f), c);
            x += 14f;
            float w = Text.CalcSize(label).x + 14f;
            Widgets.Label(new Rect(x, y, w, 22f), label);
            x += w;
        }

        private static void DrawCurveChart(Rect rect, float currentProgress, AsfrV2CurveSample snap)
        {
            Widgets.DrawBoxSolid(rect, BgChart);
            float padL = 42f;
            float padR = 14f;
            float padT = 12f;
            float padB = 24f;
            Rect plot = new Rect(rect.x + padL, rect.y + padT, rect.width - padL - padR, rect.height - padT - padB);

            Text.Font = GameFont.Tiny;
            for (int p = 0; p <= 100; p += 20)
            {
                float y = plot.yMax - plot.height * (p / 100f);
                Widgets.DrawLine(new Vector2(plot.x, y), new Vector2(plot.xMax, y), GridLine, 1f);
                Text.Anchor = TextAnchor.MiddleRight;
                GUI.color = new Color(0.70f, 0.74f, 0.80f);
                Widgets.Label(new Rect(rect.x, y - 9f, padL - 6f, 18f), p + "%");
            }

            Text.Anchor = TextAnchor.UpperCenter;
            for (int p = 0; p <= 100; p += 20)
            {
                float x = plot.x + plot.width * (p / 100f);
                Widgets.Label(new Rect(x - 18f, plot.yMax + 3f, 36f, 18f), p + "%");
            }

            float downY = plot.yMax - plot.height * 0.15f;
            Widgets.DrawLine(new Vector2(plot.x, downY), new Vector2(plot.xMax, downY), DownedLine, 1f);
            Text.Anchor = TextAnchor.LowerLeft;
            GUI.color = new Color(0.75f, 0.78f, 0.84f, 0.85f);
            Widgets.Label(new Rect(plot.x + 6f, downY - 18f, 120f, 18f), "移动倒地线 15%");
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Small;

            float[] xs = { 0f, 0.20f, 0.40f, 0.60f, 0.70f, 0.71f, 0.80f, 0.90f, 1.00f };
            for (int i = 0; i < xs.Length - 1; i++)
            {
                AsfrV2CurveSample a = AsfrV2CurveRules.Evaluate(xs[i]);
                AsfrV2CurveSample b = AsfrV2CurveRules.Evaluate(xs[i + 1]);
                float x1 = plot.x + plot.width * xs[i];
                float x2 = plot.x + plot.width * xs[i + 1];

                Widgets.DrawLine(new Vector2(x1, plot.yMax - plot.height * a.PainFactor),
                    new Vector2(x2, plot.yMax - plot.height * b.PainFactor), PainColor, 1.5f);
                Widgets.DrawLine(new Vector2(x1, plot.yMax - plot.height * a.MovingFactor),
                    new Vector2(x2, plot.yMax - plot.height * b.MovingFactor), MovingColor, 2.5f);
                Widgets.DrawLine(new Vector2(x1, plot.yMax - plot.height * a.ManipulationFactor),
                    new Vector2(x2, plot.yMax - plot.height * b.ManipulationFactor), ManipColor, 2.5f);
                Widgets.DrawLine(new Vector2(x1, plot.yMax - plot.height * a.TalkingFactor),
                    new Vector2(x2, plot.yMax - plot.height * b.TalkingFactor), TalkColor, 2.5f);
            }

            float cx = plot.x + plot.width * Mathf.Clamp01(currentProgress);
            Widgets.DrawLine(new Vector2(cx, plot.y), new Vector2(cx, plot.yMax), CursorColor, 1.5f);
            DrawMarker(cx, plot.yMax - plot.height * snap.MovingFactor, MovingColor);
            DrawMarker(cx, plot.yMax - plot.height * snap.ManipulationFactor, ManipColor);
            DrawMarker(cx, plot.yMax - plot.height * snap.TalkingFactor, TalkColor);
        }

        private static void DrawMarker(float x, float y, Color c)
        {
            Widgets.DrawBoxSolid(new Rect(x - 4f, y - 4f, 8f, 8f), Color.black);
            Widgets.DrawBoxSolid(new Rect(x - 3f, y - 3f, 6f, 6f), c);
        }

        public void ApplyProgressToActivePawn()
        {
            Pawn pawn = ActivePawn;
            if (pawn == null || pawn.Destroyed || pawn.health == null)
            {
                return;
            }

            string matDef = MaterialDefs[materialIndex];
            Hediff_AsfrSolidification solid;
            if (progress <= 0.001f)
            {
                if (AsfrApi.TryGet(pawn, out solid) && solid != null)
                {
                    pawn.health.RemoveHediff(solid);
                }
            }
            else
            {
                float clamped = Mathf.Clamp(progress, 0.01f, 0.99f);
                if (AsfrApi.TryGet(pawn, out solid) && solid != null && solid.MaterialDefName != matDef)
                {
                    pawn.health.RemoveHediff(solid);
                    solid = null;
                }

                if (solid == null)
                {
                    AsfrApi.Apply(pawn, matDef, clamped, "MEASFR_Source_Other", false);
                    AsfrApi.TryGet(pawn, out solid);
                }

                if (solid != null)
                {
                    solid.Severity = clamped;
                    pawn.health.capacities.Notify_CapacityLevelsDirty();
                    pawn.health.CheckForStateChange(null, solid);
                }
            }

            if (pawn.Drawer != null && pawn.Drawer.renderer != null)
            {
                pawn.Drawer.renderer.SetAllGraphicsDirty();
            }
        }

        public void FocusCameraOnActive()
        {
            Pawn pawn = ActivePawn;
            if (pawn != null && Find.CameraDriver != null)
            {
                Vector3 pos = pawn.DrawPos + new Vector3(1.6f, 0f, 0f);
                Find.CameraDriver.SetRootPosAndSize(pos, 11f);
            }
        }
    }
}
