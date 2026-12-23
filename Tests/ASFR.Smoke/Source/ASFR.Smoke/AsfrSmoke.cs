using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR.Smoke
{
    [StaticConstructorOnStartup]
    public static class SmokeBootstrap
    {
        static SmokeBootstrap()
        {
            SmokeRunner.Initialize();
        }
    }

    public static class SmokeRunner
    {
        public const string Prefix = "[ASFR-Smoke] ";
        private const string SmokeSwitch = "-me-asfr-smoke";
        private const string QuickSwitch = "-quicktest";
        private const int StageTicks = 60;
        private const int SelectionTimeoutTicks = 600;
        private const float Tolerance = 0.02f;

        public static bool Enabled;
        public static bool LifecycleEnabled;
        public static bool VisualEnabled;
        public static bool VisualEdgeEnabled;
        public static bool M2SuiteEnabled;
        public static bool M2ReloadEnabled;
        public static bool M3Batch1Enabled;
        public static bool M3Batch1ReloadEnabled;
        public static bool M3Batch2Enabled;
        public static bool M3Batch3Enabled;
        public static bool M3Batch3ReloadEnabled;
        public static bool NextBatch1Enabled;
        public static bool NextBatch1ReloadEnabled;
        public static bool NextBatch1MigEnabled;
        public static bool NextBatch2Enabled;
        public static bool NextBatch2ReloadEnabled;
        public static bool NextBatch1P0Enabled;
        public static bool NextBatch1P0ReloadEnabled;
        public static bool NextBatch3Enabled;
        public static bool NextBatch3ReloadEnabled;
        public static bool NextBatch4Enabled;
        public static bool NextBatch4ReloadEnabled;
        public static bool NextBatch4Reload2Enabled;
        public static bool M33Enabled;
        public static bool M33ReloadEnabled;
        public static bool B10Enabled;
        public static bool B10ReloadEnabled;
        public static bool B11Enabled;
        public static bool B11ReloadEnabled;
        public static bool B12Enabled;
        public static bool B12ReloadEnabled;
        public static bool B2Enabled;
        public static bool B2ReloadEnabled;
        public static bool B3ProbeEnabled;
        public static bool B3Enabled;
        public static bool M31Enabled;
        public static bool M31ReloadEnabled;
        public static bool M32Enabled;
        public static bool M32ReloadEnabled;
        public static bool GrenadeEnabled;
        public static bool GrenadeReloadEnabled;
        public static bool GrenadeOldSaveEnabled;
        public static bool Fix34AEnabled;
        public static bool Fix34AReloadEnabled;
        public static bool Fix34AReproEnabled;
        public static bool Fix34AReproReloadEnabled;
        public static bool Fix34BReproEnabled;
        public static bool Fix34AnyEnabled => Fix34AEnabled || Fix34AReloadEnabled || Fix34AReproEnabled || Fix34AReproReloadEnabled || Fix34BReproEnabled;
        public static bool Fix34GearEnabled;
        public static bool Fix34GearReloadEnabled;
        public static bool Fix34GearOldSaveEnabled;
        public static bool M34PrepEnabled;
        public static bool M34MainEnabled;
        public static bool M34ReloadEnabled;
        public static bool M34FaultsEnabled;
        public static bool M34FaultsReloadEnabled;
        public static bool M380LiveEnabled;
        public static bool M380ReloadEnabled;
        public static bool M380RLiveEnabled;
        public static bool M380RReload1Enabled;
        public static bool M380RReload2Enabled;
        public static bool R2NeonSuppEnabled;
        public static bool Visual36VEnabled;
        public static bool R3LiveEnabled;
        public static bool R3Cold1Enabled;
        public static bool R4IntLiveEnabled;
        public static bool R4IntCold1Enabled;
        public static bool R4IntCold2Enabled;
        public static bool M37EProbeEnabled;
        public static bool R5SuppLiveEnabled;
        public static bool R5SuppCold1Enabled;
        public static bool R6ZhDiagEnabled;
        public static bool R6AnimalReclaimEnabled;
        public static bool R6RingLiveEnabled;
        public static bool R6RingCold1Enabled;
        public static bool R6RingCold2Enabled;
        public static bool R7LiveEnabled;
        public static bool R7Cold1Enabled;
        public static bool R7Cold2Enabled;
        public static bool R7EnEnabled;
        public static bool R8LiveEnabled;
        public static bool R8Cold1Enabled;
        public static bool R8Cold2Enabled;
        public static bool R8EnEnabled;
        public static bool R9SosLive1Enabled;
        public static bool R9SosColdAEnabled;
        public static bool R9SosColdBEnabled;
        public static bool R9SosBranchesEnabled;
        public static bool R9SosEnEnabled;
        public static bool Alpha2LiveEnabled;
        public static bool Alpha2ReloadEnabled;
        public static bool Alpha2LegacyReloadEnabled;
        public static bool Alpha3LiveEnabled;
        public static bool Alpha3ReloadEnabled;
        public static bool Alpha3LegacyReloadEnabled;
        public static bool Fix2LiveEnabled;
        public static bool Fix2ReloadEnabled;
        private static bool initialized;
        private static bool started;
        private static bool active;
        private static bool finished;
        private static bool failed;
        private static int waitTicks;
        private static int selectionDeadline;
        private static int sealedCount;
        private static int quitFrames = -1;
        private static Pawn pawn;
        private static Comp_MindExpansion comp;
        private static Hediff_AsfrSolidification hediff;
        private static Thing catalyst;
        private static float baseMoving;
        private static float baseManipulation;
        private static float baseTalking;
        private static float baseConsciousness;
        private static Step step;

        private enum Step
        {
            WaitForPawn,
            AfterCatalyst,
            After60,
            After80,
            After100,
            AfterRemove,
            AfterRepeat,
            Done
        }

        public static void Initialize()
        {
            if (initialized)
            {
                return;
            }

            initialized = true;
            string[] args = Environment.GetCommandLineArgs();
            bool hasSmoke = HasArg(args, SmokeSwitch);
            bool hasQuicktest = HasArg(args, QuickSwitch);
            bool sandbox = IsSandboxSavePath();
            bool hasReload = HasArg(args, "-me-asfr-m2reload");
            bool hasM3B1Reload = HasArg(args, "-me-asfr-m3b1-reload");
            bool hasM3B3Reload = HasArg(args, "-me-asfr-m3b3-reload");
            bool hasNextB1Reload = HasArg(args, "-me-asfr-next-b1-reload");
            bool hasNextB1Mig = HasArg(args, "-me-asfr-next-b1-mig");
            bool hasNextB2Reload = HasArg(args, "-me-asfr-next-b2-reload");
            bool hasNextB1P0Reload = HasArg(args, "-me-asfr-next-b1-p0-reload");
            bool hasNextB3Reload = HasArg(args, "-me-asfr-next-b3-reload");
            bool hasNextB4Reload = HasArg(args, "-me-asfr-next-b4-reload");
            bool hasNextB4Reload2 = HasArg(args, "-me-asfr-next-b4-reload2");
            bool hasM33Reload = HasArg(args, "-me-asfr-m33-reload");
            bool hasB10 = HasArg(args, "-me-asfr-b10");
            bool hasB10Reload = HasArg(args, "-me-asfr-b10-reload");
            bool hasB11 = HasArg(args, "-me-asfr-b11");
            bool hasB11Reload = HasArg(args, "-me-asfr-b11-reload");
            bool hasB12 = HasArg(args, "-me-asfr-b12");
            bool hasB12Reload = HasArg(args, "-me-asfr-b12-reload");
            bool hasB2 = HasArg(args, "-me-asfr-b2");
            bool hasB2Reload = HasArg(args, "-me-asfr-b2-reload");
            bool hasB3Probe = HasArg(args, "-me-asfr-b3-probe");
            bool hasB3 = HasArg(args, "-me-asfr-b3");
            bool hasM31Reload = HasArg(args, "-me-asfr-m31-reload");
            bool hasM32Reload = HasArg(args, "-me-asfr-m32-reload");
            bool hasGrenade = HasArg(args, "-me-asfr-grenade");
            bool hasGrenadeReload = HasArg(args, "-me-asfr-grenade-reload");
            bool hasGrenadeOldSave = HasArg(args, "-me-asfr-grenade-oldsave");
            bool hasFix34A = HasArg(args, "-me-asfr-fix34-a");
            bool hasFix34AReload = HasArg(args, "-me-asfr-fix34-a-reload");
            bool hasFix34ARepro = HasArg(args, "-me-asfr-fix34-a-repro");
            bool hasFix34AReproReload = HasArg(args, "-me-asfr-fix34-a-repro-reload");
            bool hasFix34B = HasArg(args, "-me-asfr-fix34-b");
            bool hasFix34Gear = HasArg(args, "-me-asfr-fix34-gear");
            bool hasFix34GearReload = HasArg(args, "-me-asfr-fix34-gear-reload");
            bool hasFix34GearOldSave = HasArg(args, "-me-asfr-fix34-gear-oldsave");
            bool hasM34Prep = HasArg(args, "-me-asfr-m34-prep");
            bool hasM34Main = HasArg(args, "-me-asfr-m34-main");
            bool hasM34Reload = HasArg(args, "-me-asfr-m34-reload");
            bool hasM34Faults = HasArg(args, "-me-asfr-m34-faults");
            bool hasM34FaultsReload = HasArg(args, "-me-asfr-m34-faults-reload");
            bool hasM380Live = HasArg(args, "-me-asfr-m38-0-live");
            bool hasM380Reload = HasArg(args, "-me-asfr-m38-0-reload");
            bool hasM380RLive = HasArg(args, "-me-asfr-m380r-live");
            bool hasM380RReload1 = HasArg(args, "-me-asfr-m380r-reload1");
            bool hasM380RReload2 = HasArg(args, "-me-asfr-m380r-reload2");
            bool hasR2NeonSupp = HasArg(args, "-me-asfr-r2-neon-supp");
            bool hasVisual36V = HasArg(args, "-me-asfr-36v-visual");
            bool hasR3Live = HasArg(args, "-me-asfr-r3-live");
            bool hasR3Cold1 = HasArg(args, "-me-asfr-r3-cold1");
            bool hasR4IntLive = HasArg(args, "-me-asfr-r4-int-live");
            bool hasR4IntCold1 = HasArg(args, "-me-asfr-r4-int-cold1");
            bool hasR4IntCold2 = HasArg(args, "-me-asfr-r4-int-cold2");
            bool hasM37EProbe = HasArg(args, "-me-asfr-37e-probe");
            bool hasR5SuppLive = HasArg(args, "-me-asfr-r5-supp-live");
            bool hasR5SuppCold1 = HasArg(args, "-me-asfr-r5-supp-cold1");
            bool hasR6ZhDiag = HasArg(args, "-me-asfr-r6-zh-diag");
            bool hasR6AnimalReclaim = HasArg(args, "-me-asfr-r6-animal-reclaim");
            bool hasR6RingLive = HasArg(args, "-me-asfr-r6-ring-live");
            bool hasR6RingCold1 = HasArg(args, "-me-asfr-r6-ring-cold1");
            bool hasR6RingCold2 = HasArg(args, "-me-asfr-r6-ring-cold2");
            bool hasR7Live = HasArg(args, "-me-asfr-r7-live");
            bool hasR7Cold1 = HasArg(args, "-me-asfr-r7-cold1");
            bool hasR7Cold2 = HasArg(args, "-me-asfr-r7-cold2");
            bool hasR7En = HasArg(args, "-me-asfr-r7-en");
            bool hasR8Live = HasArg(args, "-me-asfr-r8-live");
            bool hasR8Cold1 = HasArg(args, "-me-asfr-r8-cold1");
            bool hasR8Cold2 = HasArg(args, "-me-asfr-r8-cold2");
            bool hasR8En = HasArg(args, "-me-asfr-r8-en");
            bool hasR9SosLive1 = HasArg(args, "-me-asfr-r9-sos-live1");
            bool hasR9SosColdA = HasArg(args, "-me-asfr-r9-sos-colda");
            bool hasR9SosColdB = HasArg(args, "-me-asfr-r9-sos-coldb");
            bool hasR9SosBranches = HasArg(args, "-me-asfr-r9-sos-branches");
            bool hasR9SosEn = HasArg(args, "-me-asfr-r9-sos-en");
            bool hasAlpha2Live = HasArg(args, "-me-asfr-alpha2");
            bool hasAlpha2Reload = HasArg(args, "-me-asfr-alpha2-reload");
            bool hasAlpha2LegacyReload = HasArg(args, "-me-asfr-alpha2-legacy-reload");
            bool hasAlpha3Live = HasArg(args, "-me-asfr-alpha3");
            bool hasAlpha3Reload = HasArg(args, "-me-asfr-alpha3-reload");
            bool hasAlpha3LegacyReload = HasArg(args, "-me-asfr-alpha3-legacy-reload");
            bool hasFix2Live = HasArg(args, "-me-asfr-fix2");
            bool hasFix2Reload = HasArg(args, "-me-asfr-fix2-reload");
            Enabled = hasSmoke
                && sandbox
                && (hasQuicktest || hasReload || hasM3B1Reload || hasM3B3Reload || hasNextB1Reload || hasNextB1Mig || hasNextB2Reload || hasNextB1P0Reload || hasNextB3Reload || hasNextB4Reload || hasNextB4Reload2 || hasM33Reload || hasB10 || hasB10Reload || hasB11 || hasB11Reload || hasB12 || hasB12Reload || hasB2 || hasB2Reload || hasB3Probe || hasB3 || hasM31Reload || hasM32Reload || hasGrenadeReload || hasGrenadeOldSave || hasFix34A || hasFix34AReload || hasFix34ARepro || hasFix34AReproReload || hasFix34B || hasFix34Gear || hasFix34GearReload || hasFix34GearOldSave || hasM34Prep || hasM34Main || hasM34Reload || hasM34Faults || hasM34FaultsReload || hasM380Live || hasM380Reload || hasM380RLive || hasM380RReload1 || hasM380RReload2 || hasR2NeonSupp || hasVisual36V || hasR3Live || hasR3Cold1 || hasR4IntLive || hasR4IntCold1 || hasR4IntCold2 || hasM37EProbe || hasR5SuppLive || hasR5SuppCold1 || hasR6ZhDiag || hasR6AnimalReclaim || hasR6RingLive || hasR6RingCold1 || hasR6RingCold2 || hasR7Live || hasR7Cold1 || hasR7Cold2 || hasR7En || hasR8Live || hasR8Cold1 || hasR8Cold2 || hasR8En || hasR9SosLive1 || hasR9SosColdA || hasR9SosColdB || hasR9SosBranches || hasR9SosEn || hasAlpha2Live || hasAlpha2Reload || hasAlpha2LegacyReload || hasAlpha3Live || hasAlpha3Reload || hasAlpha3LegacyReload || hasFix2Live || hasFix2Reload);
            if (!Enabled)
            {
                return;
            }

            LifecycleEnabled = hasQuicktest && HasArg(args, "-me-asfr-lifecycle");
            VisualEnabled = hasQuicktest && HasArg(args, "-me-asfr-visual");
            M2SuiteEnabled = hasQuicktest
                && hasSmoke
                && sandbox
                && HasArg(args, "-me-asfr-m2suite");
            M2ReloadEnabled = hasSmoke
                && sandbox
                && hasReload;
            M3Batch1Enabled = hasQuicktest
                && hasSmoke
                && sandbox
                && HasArg(args, "-me-asfr-m3b1");
            M3Batch1ReloadEnabled = hasSmoke
                && sandbox
                && hasM3B1Reload;
            M3Batch2Enabled = hasQuicktest
                && hasSmoke
                && sandbox
                && HasArg(args, "-me-asfr-m3b2");
            M3Batch3Enabled = hasQuicktest
                && hasSmoke
                && sandbox
                && HasArg(args, "-me-asfr-m3b3");
            M3Batch3ReloadEnabled = hasSmoke
                && sandbox
                && hasM3B3Reload;
            NextBatch1Enabled = hasQuicktest
                && hasSmoke
                && sandbox
                && HasArg(args, "-me-asfr-next-b1");
            NextBatch1ReloadEnabled = hasSmoke
                && sandbox
                && hasNextB1Reload;
            NextBatch1MigEnabled = hasSmoke
                && sandbox
                && hasNextB1Mig;
            NextBatch2Enabled = hasQuicktest
                && hasSmoke
                && sandbox
                && HasArg(args, "-me-asfr-next-b2");
            NextBatch2ReloadEnabled = hasSmoke
                && sandbox
                && hasNextB2Reload;
            NextBatch1P0Enabled = hasQuicktest
                && hasSmoke
                && sandbox
                && HasArg(args, "-me-asfr-next-b1-p0");
            NextBatch1P0ReloadEnabled = hasSmoke
                && sandbox
                && hasNextB1P0Reload;
            NextBatch3Enabled = hasQuicktest
                && hasSmoke
                && sandbox
                && HasArg(args, "-me-asfr-next-b3");
            NextBatch3ReloadEnabled = hasSmoke
                && sandbox
                && hasNextB3Reload;
            NextBatch4Enabled = hasQuicktest
                && hasSmoke
                && sandbox
                && HasArg(args, "-me-asfr-next-b4");
            NextBatch4ReloadEnabled = hasSmoke
                && sandbox
                && hasNextB4Reload;
            NextBatch4Reload2Enabled = hasSmoke
                && sandbox
                && hasNextB4Reload2;
            M33Enabled = hasQuicktest
                && hasSmoke
                && sandbox
                && HasArg(args, "-me-asfr-m33");
            M33ReloadEnabled = hasSmoke
                && sandbox
                && hasM33Reload;
            B10Enabled = hasQuicktest
                && hasSmoke
                && sandbox
                && hasB10;
            B10ReloadEnabled = hasSmoke
                && sandbox
                && hasB10Reload;
            B11Enabled = hasQuicktest
                && hasSmoke
                && sandbox
                && hasB11;
            B11ReloadEnabled = hasSmoke
                && sandbox
                && hasB11Reload;
            B12Enabled = hasQuicktest
                && hasSmoke
                && sandbox
                && hasB12;
            B12ReloadEnabled = hasSmoke
                && sandbox
                && hasB12Reload;
            B2Enabled = hasQuicktest
                && hasSmoke
                && sandbox
                && hasB2;
            B2ReloadEnabled = hasSmoke
                && sandbox
                && hasB2Reload;
            B3ProbeEnabled = hasQuicktest
                && hasSmoke
                && sandbox
                && hasB3Probe;
            B3Enabled = hasQuicktest
                && hasSmoke
                && sandbox
                && hasB3;
            M31Enabled = hasQuicktest
                && hasSmoke
                && sandbox
                && HasArg(args, "-me-asfr-m31");
            M31ReloadEnabled = hasSmoke
                && sandbox
                && hasM31Reload;
            M32Enabled = hasQuicktest
                && hasSmoke
                && sandbox
                && HasArg(args, "-me-asfr-m32");
            M32ReloadEnabled = hasSmoke
                && sandbox
                && hasM32Reload;
            GrenadeEnabled = hasQuicktest
                && hasSmoke
                && sandbox
                && hasGrenade;
            GrenadeReloadEnabled = hasSmoke
                && sandbox
                && hasGrenadeReload;
            GrenadeOldSaveEnabled = hasSmoke
                && sandbox
                && hasGrenadeOldSave;
            Fix34AEnabled = hasQuicktest && hasSmoke && sandbox && hasFix34A;
            Fix34AReloadEnabled = hasSmoke && sandbox && hasFix34AReload;
            Fix34AReproEnabled = hasSmoke && sandbox && hasFix34ARepro;
            Fix34AReproReloadEnabled = hasSmoke && sandbox && hasFix34AReproReload;
            Fix34BReproEnabled = hasSmoke && sandbox && hasFix34B;
            Fix34GearEnabled = hasQuicktest && hasSmoke && sandbox && hasFix34Gear;
            Fix34GearReloadEnabled = hasSmoke && sandbox && hasFix34GearReload;
            Fix34GearOldSaveEnabled = hasSmoke && sandbox && hasFix34GearOldSave;
            M34PrepEnabled = hasQuicktest && hasSmoke && sandbox && hasM34Prep;
            M34MainEnabled = hasQuicktest && hasSmoke && sandbox && hasM34Main;
            M34ReloadEnabled = hasSmoke && sandbox && hasM34Reload;
            M34FaultsEnabled = hasQuicktest && hasSmoke && sandbox && hasM34Faults;
            M34FaultsReloadEnabled = hasSmoke && sandbox && hasM34FaultsReload;
            M380LiveEnabled = hasQuicktest && hasSmoke && sandbox && hasM380Live;
            M380ReloadEnabled = hasSmoke && sandbox && hasM380Reload;
            M380RLiveEnabled = hasQuicktest && hasSmoke && sandbox && hasM380RLive;
            M380RReload1Enabled = hasSmoke && sandbox && hasM380RReload1;
            M380RReload2Enabled = hasSmoke && sandbox && hasM380RReload2;
            R2NeonSuppEnabled = hasQuicktest && hasSmoke && sandbox && hasR2NeonSupp;
            Visual36VEnabled = hasQuicktest && hasSmoke && sandbox && hasVisual36V;
            R3LiveEnabled = hasQuicktest && hasSmoke && sandbox && hasR3Live;
            R3Cold1Enabled = hasSmoke && sandbox && hasR3Cold1;
            R4IntLiveEnabled = hasQuicktest && hasSmoke && sandbox && hasR4IntLive;
            R4IntCold1Enabled = hasSmoke && sandbox && hasR4IntCold1;
            R4IntCold2Enabled = hasSmoke && sandbox && hasR4IntCold2;
            M37EProbeEnabled = hasQuicktest && hasSmoke && sandbox && hasM37EProbe;
            R5SuppLiveEnabled = hasQuicktest && hasSmoke && sandbox && hasR5SuppLive;
            R5SuppCold1Enabled = hasSmoke && sandbox && hasR5SuppCold1;
            R6ZhDiagEnabled = hasQuicktest && hasSmoke && sandbox && hasR6ZhDiag;
            R6AnimalReclaimEnabled = hasQuicktest && hasSmoke && sandbox && hasR6AnimalReclaim;
            R6RingLiveEnabled = hasQuicktest && hasSmoke && sandbox && hasR6RingLive;
            R6RingCold1Enabled = hasSmoke && sandbox && hasR6RingCold1;
            R6RingCold2Enabled = hasSmoke && sandbox && hasR6RingCold2;
            R7LiveEnabled = hasQuicktest && hasSmoke && sandbox && hasR7Live;
            R7Cold1Enabled = hasSmoke && sandbox && hasR7Cold1;
            R7Cold2Enabled = hasSmoke && sandbox && hasR7Cold2;
            R7EnEnabled = hasQuicktest && hasSmoke && sandbox && hasR7En;
            R8LiveEnabled = hasQuicktest && hasSmoke && sandbox && hasR8Live;
            R8Cold1Enabled = hasSmoke && sandbox && hasR8Cold1;
            R8Cold2Enabled = hasSmoke && sandbox && hasR8Cold2;
            R8EnEnabled = hasQuicktest && hasSmoke && sandbox && hasR8En;
            R9SosLive1Enabled = hasQuicktest && hasSmoke && sandbox && hasR9SosLive1;
            R9SosColdAEnabled = hasSmoke && sandbox && hasR9SosColdA;
            R9SosColdBEnabled = hasSmoke && sandbox && hasR9SosColdB;
            R9SosBranchesEnabled = hasQuicktest && hasSmoke && sandbox && hasR9SosBranches;
            R9SosEnEnabled = hasQuicktest && hasSmoke && sandbox && hasR9SosEn;
            Alpha2LiveEnabled = hasQuicktest && hasSmoke && sandbox && hasAlpha2Live;
            Alpha2ReloadEnabled = hasSmoke && sandbox && hasAlpha2Reload;
            Alpha2LegacyReloadEnabled = hasSmoke && sandbox && hasAlpha2LegacyReload;
            Alpha3LiveEnabled = hasQuicktest && hasSmoke && sandbox && hasAlpha3Live;
            Alpha3ReloadEnabled = hasSmoke && sandbox && hasAlpha3Reload;
            Alpha3LegacyReloadEnabled = hasSmoke && sandbox && hasAlpha3LegacyReload;
            Fix2LiveEnabled = hasQuicktest && hasSmoke && sandbox && hasFix2Live;
            Fix2ReloadEnabled = hasSmoke && sandbox && hasFix2Reload;
            VisualEdgeEnabled = hasQuicktest
                && hasSmoke
                && sandbox
                && HasArg(args, "-me-asfr-visual-edge");
            if (LifecycleEnabled && VisualEnabled)
            {
                Log.Error("[ASFR-Visual] CONFLICT -me-asfr-lifecycle and -me-asfr-visual cannot be combined; no tests run.");
                Log.Error("[ASFR-Visual] RESULT=FAIL");
                Application.Quit();
                return;
            }

            int modeCount = (LifecycleEnabled ? 1 : 0)
                + (VisualEnabled ? 1 : 0)
                + (VisualEdgeEnabled ? 1 : 0)
                + (M2SuiteEnabled ? 1 : 0)
                + (M2ReloadEnabled ? 1 : 0)
                + (M3Batch1Enabled ? 1 : 0)
                + (M3Batch1ReloadEnabled ? 1 : 0)
                + (M3Batch2Enabled ? 1 : 0)
                + (M3Batch3Enabled ? 1 : 0)
                + (M3Batch3ReloadEnabled ? 1 : 0)
                + (NextBatch1Enabled ? 1 : 0)
                + (NextBatch1ReloadEnabled ? 1 : 0)
                + (NextBatch1MigEnabled ? 1 : 0)
                + (NextBatch2Enabled ? 1 : 0)
                + (NextBatch2ReloadEnabled ? 1 : 0)
                + (NextBatch1P0Enabled ? 1 : 0)
                + (NextBatch1P0ReloadEnabled ? 1 : 0)
                + (NextBatch3Enabled ? 1 : 0)
                + (NextBatch3ReloadEnabled ? 1 : 0)
                + (NextBatch4Enabled ? 1 : 0)
                + (NextBatch4ReloadEnabled ? 1 : 0)
                + (NextBatch4Reload2Enabled ? 1 : 0)
                + (M33Enabled ? 1 : 0)
                + (M33ReloadEnabled ? 1 : 0)
                + (B10Enabled ? 1 : 0)
                + (B10ReloadEnabled ? 1 : 0)
                + (B11Enabled ? 1 : 0)
                + (B11ReloadEnabled ? 1 : 0)
                + (B12Enabled ? 1 : 0)
                + (B12ReloadEnabled ? 1 : 0)
                + (B2Enabled ? 1 : 0)
                + (B2ReloadEnabled ? 1 : 0)
                + (B3ProbeEnabled ? 1 : 0)
                + (B3Enabled ? 1 : 0)
                + (M31Enabled ? 1 : 0)
                + (M31ReloadEnabled ? 1 : 0)
                + (M32Enabled ? 1 : 0)
                + (M32ReloadEnabled ? 1 : 0)
                + (GrenadeEnabled ? 1 : 0)
                + (GrenadeReloadEnabled ? 1 : 0)
                + (GrenadeOldSaveEnabled ? 1 : 0)
                + (Fix34AEnabled ? 1 : 0)
                + (Fix34AReloadEnabled ? 1 : 0)
                + (Fix34AReproEnabled ? 1 : 0)
                + (Fix34AReproReloadEnabled ? 1 : 0)
                + (Fix34BReproEnabled ? 1 : 0)
                + (Fix34GearEnabled ? 1 : 0)
                + (Fix34GearReloadEnabled ? 1 : 0)
                + (Fix34GearOldSaveEnabled ? 1 : 0)
                + (M34PrepEnabled ? 1 : 0)
                + (M34MainEnabled ? 1 : 0)
                + (M34ReloadEnabled ? 1 : 0)
                + (M34FaultsEnabled ? 1 : 0)
                + (M34FaultsReloadEnabled ? 1 : 0)
                + (M380LiveEnabled ? 1 : 0)
                + (M380ReloadEnabled ? 1 : 0)
                + (M380RLiveEnabled ? 1 : 0)
                + (M380RReload1Enabled ? 1 : 0)
                + (M380RReload2Enabled ? 1 : 0)
                + (R2NeonSuppEnabled ? 1 : 0)
                + (Visual36VEnabled ? 1 : 0)
                + (R3LiveEnabled ? 1 : 0)
                + (R3Cold1Enabled ? 1 : 0)
                + (R4IntLiveEnabled ? 1 : 0)
                + (R4IntCold1Enabled ? 1 : 0)
                + (R4IntCold2Enabled ? 1 : 0)
                + (M37EProbeEnabled ? 1 : 0)
                + (R5SuppLiveEnabled ? 1 : 0)
                + (R5SuppCold1Enabled ? 1 : 0)
                + (R6ZhDiagEnabled ? 1 : 0)
                + (R6AnimalReclaimEnabled ? 1 : 0)
                + (R6RingLiveEnabled ? 1 : 0)
                + (R6RingCold1Enabled ? 1 : 0)
                + (R6RingCold2Enabled ? 1 : 0)
                + (R7LiveEnabled ? 1 : 0)
                + (R7Cold1Enabled ? 1 : 0)
                + (R7Cold2Enabled ? 1 : 0)
                + (R7EnEnabled ? 1 : 0)
                + (R8LiveEnabled ? 1 : 0)
                + (R8Cold1Enabled ? 1 : 0)
                + (R8Cold2Enabled ? 1 : 0)
                + (R8EnEnabled ? 1 : 0)
                + (R9SosLive1Enabled ? 1 : 0)
                + (R9SosColdAEnabled ? 1 : 0)
                + (R9SosColdBEnabled ? 1 : 0)
                + (R9SosBranchesEnabled ? 1 : 0)
                + (R9SosEnEnabled ? 1 : 0)
                + (Alpha2LiveEnabled ? 1 : 0)
                + (Alpha2ReloadEnabled ? 1 : 0)
                + (Alpha2LegacyReloadEnabled ? 1 : 0)
                + (Alpha3LiveEnabled ? 1 : 0)
                + (Alpha3ReloadEnabled ? 1 : 0)
                + (Alpha3LegacyReloadEnabled ? 1 : 0)
                + (Fix2LiveEnabled ? 1 : 0)
                + (Fix2ReloadEnabled ? 1 : 0);
            if (modeCount > 1)
            {
                string conflictLine = Prefix + "CONFLICT multiple ASFR test modes active";
                if (LifecycleEnabled)
                {
                    conflictLine += " -me-asfr-lifecycle";
                    Log.Error("[ASFR-Lifecycle] CONFLICT multiple modes active; no tests run.");
                }

                if (VisualEnabled)
                {
                    conflictLine += " -me-asfr-visual";
                    Log.Error("[ASFR-Visual] CONFLICT multiple modes active; no tests run.");
                }

                if (VisualEdgeEnabled)
                {
                    conflictLine += " -me-asfr-visual-edge";
                    Log.Error("[ASFR-VisualEdge] CONFLICT multiple modes active; no tests run.");
                    Log.Error("[ASFR-VisualEdge] RESULT=FAIL");
                }

                if (M2SuiteEnabled)
                {
                    conflictLine += " -me-asfr-m2suite";
                    Log.Error("[ASFR-M2Suite] CONFLICT multiple modes active; no tests run.");
                }

                if (M2ReloadEnabled)
                {
                    conflictLine += " -me-asfr-m2reload";
                    Log.Error("[ASFR-M2Reload] CONFLICT multiple modes active; no tests run.");
                }

                if (B10Enabled)
                {
                    conflictLine += " -me-asfr-b10";
                    Log.Error("[ASFR-B10] CONFLICT multiple modes active; no tests run.");
                }

                if (B10ReloadEnabled)
                {
                    conflictLine += " -me-asfr-b10-reload";
                    Log.Error("[ASFR-B10Reload] CONFLICT multiple modes active; no tests run.");
                }

                if (B11Enabled)
                {
                    conflictLine += " -me-asfr-b11";
                    Log.Error("[ASFR-B11] CONFLICT multiple modes active; no tests run.");
                }

                if (B11ReloadEnabled)
                {
                    conflictLine += " -me-asfr-b11-reload";
                    Log.Error("[ASFR-B11Reload] CONFLICT multiple modes active; no tests run.");
                }

                if (B12Enabled)
                {
                    conflictLine += " -me-asfr-b12";
                    Log.Error("[ASFR-B12] CONFLICT multiple modes active; no tests run.");
                }

                if (B12ReloadEnabled)
                {
                    conflictLine += " -me-asfr-b12-reload";
                    Log.Error("[ASFR-B12Reload] CONFLICT multiple modes active; no tests run.");
                }

                if (B2Enabled)
                {
                    conflictLine += " -me-asfr-b2";
                    Log.Error("[ASFR-B2] CONFLICT multiple modes active; no tests run.");
                }

                if (B2ReloadEnabled)
                {
                    conflictLine += " -me-asfr-b2-reload";
                    Log.Error("[ASFR-B2Reload] CONFLICT multiple modes active; no tests run.");
                }

                if (B3ProbeEnabled)
                {
                    conflictLine += " -me-asfr-b3-probe";
                    Log.Error("[ASFR-B3Probe] CONFLICT multiple modes active; no tests run.");
                }

                if (B3Enabled)
                {
                    conflictLine += " -me-asfr-b3";
                    Log.Error("[ASFR-B3] CONFLICT multiple modes active; no tests run.");
                }

                if (Fix34GearEnabled)
                {
                    conflictLine += " -me-asfr-fix34-gear";
                    Log.Error("[ASFR-Fix34Gear] CONFLICT multiple modes active; no tests run.");
                }

                if (Fix34GearReloadEnabled)
                {
                    conflictLine += " -me-asfr-fix34-gear-reload";
                    Log.Error("[ASFR-Fix34GearReload] CONFLICT multiple modes active; no tests run.");
                }

                if (Fix34GearOldSaveEnabled)
                {
                    conflictLine += " -me-asfr-fix34-gear-oldsave";
                    Log.Error("[ASFR-Fix34GearOld] CONFLICT multiple modes active; no tests run.");
                }

                Log.Error(conflictLine);
                Application.Quit();
                return;
            }

            if (M2ReloadEnabled)
            {
                try
                {
                    AsfrM2SuiteRunner.ArmReloadListener();
                }
                catch (Exception ex)
                {
                    Log.Error("[ASFR-M2Reload] FATAL failed to arm reload listener: "
                        + ex.GetType().Name + ": " + ex.Message);
                    Log.Error("[ASFR-M2Reload] RESULT=FAIL");
                    Application.Quit();
                    return;
                }
            }

            if (M3Batch1ReloadEnabled)
            {
                AsfrM3Batch1Runner.ArmReloadListener();
            }

            if (M3Batch3ReloadEnabled)
            {
                AsfrM3Batch3Runner.ArmReloadListener();
            }

            if (NextBatch1ReloadEnabled || NextBatch1MigEnabled)
            {
                AsfrNextBatch1Runner.ArmReloadListener();
            }

            if (NextBatch2ReloadEnabled)
            {
                AsfrNextBatch2Runner.ArmReloadListener();
            }

            if (NextBatch1P0ReloadEnabled)
            {
                AsfrNextBatch1P0Runner.ArmReloadListener();
            }

            if (NextBatch3ReloadEnabled)
            {
                AsfrNextBatch3Runner.ArmReloadListener();
            }

            if (NextBatch4ReloadEnabled || NextBatch4Reload2Enabled)
            {
                AsfrNextBatch4Runner.ArmReloadListener();
            }

            if (M33ReloadEnabled)
            {
                AsfrM33TraceRunner.ArmReloadListener();
            }

            if (B10ReloadEnabled)
            {
                AsfrB10Runner.ArmReloadListener();
            }

            if (B11ReloadEnabled)
            {
                AsfrB11Runner.ArmReloadListener();
            }

            if (B12ReloadEnabled)
            {
                AsfrB12Runner.ArmReloadListener();
            }

            if (B2ReloadEnabled)
            {
                AsfrB2Runner.ArmReloadListener();
            }

            if (M32ReloadEnabled)
            {
                AsfrM32StatueRunner.ArmReloadListener();
            }

            Harmony harmony = null;
            try
            {
                harmony = new Harmony("xp.mindexpansion.asfr.smoke");
                harmony.PatchAll(Assembly.GetExecutingAssembly());
            }
            catch (Exception ex)
            {
                Log.Error(Prefix + "FATAL Harmony init: " + ex);
                Log.Error(Prefix + "RESULT=FAIL");
                Application.Quit();
                return;
            }

            if (B2Enabled || B2ReloadEnabled || B3ProbeEnabled || B3Enabled)
            {
                Log.Message(Prefix + "armed B2=" + B2Enabled + " B2Reload=" + B2ReloadEnabled
                    + " B3Probe=" + B3ProbeEnabled + " B3=" + B3Enabled);
            }

            if (LifecycleEnabled)
            {
                try
                {
                    MethodInfo target = AccessTools.Method(
                        typeof(Pawn_HealthTracker),
                        nameof(Pawn_HealthTracker.CheckForStateChange));
                    if (target == null)
                    {
                        AsfrLifecycleRunner.HealthProbeAvailable = false;
                        Log.Warning("[ASFR-Lifecycle] GAP healthProbe=unavailable target=missing");
                    }
                    else
                    {
                        HarmonyMethod probe = new HarmonyMethod(
                            typeof(Patch_LifecycleHealthCallback),
                            nameof(Patch_LifecycleHealthCallback.Postfix));
                        probe.priority = Priority.Last;
                        harmony.Patch(target, postfix: probe);
                        AsfrLifecycleRunner.HealthProbeAvailable = true;
                    }
                }
                catch (Exception ex)
                {
                    AsfrLifecycleRunner.HealthProbeAvailable = false;
                    Log.Warning("[ASFR-Lifecycle] GAP healthProbe unavailable: "
                        + ex.GetType().Name + ": " + ex.Message);
                }
            }
        }

        public static void BeginNewGame()
        {
            if (!Enabled || started)
            {
                return;
            }

            started = true;
            active = true;
            waitTicks = 5;
            selectionDeadline = 0;
            sealedCount = 0;
            quitFrames = -1;
            if (Find.TickManager != null)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            }

            if (LifecycleEnabled)
            {
                AsfrLifecycleRunner.Begin();
                return;
            }

            if (VisualEnabled)
            {
                AsfrVisualRunner.Begin();
                return;
            }

            if (VisualEdgeEnabled)
            {
                AsfrVisualEdgeRunner.Begin();
                return;
            }

            if (M2SuiteEnabled)
            {
                AsfrM2SuiteRunner.Begin();
                return;
            }

            if (M2ReloadEnabled)
            {
                Info("m2reload armed; waiting for ME_M2_Suite auto-load from main menu");
                return;
            }

            if (M3Batch1Enabled)
            {
                AsfrM3Batch1Runner.Begin();
                return;
            }

            if (M3Batch1ReloadEnabled)
            {
                Info("m3b1reload armed; waiting for ME_M3_B1 auto-load from main menu");
                return;
            }

            if (M3Batch2Enabled)
            {
                AsfrM3Batch2Runner.Begin();
                return;
            }

            if (M3Batch3Enabled)
            {
                AsfrM3Batch3Runner.Begin();
                return;
            }

            if (M3Batch3ReloadEnabled)
            {
                Info("m3b3reload armed; waiting for ME_M3_B3 auto-load from main menu");
                return;
            }

            if (NextBatch1Enabled)
            {
                AsfrNextBatch1Runner.Begin();
                return;
            }

            if (NextBatch1ReloadEnabled)
            {
                Info("nextb1reload armed; waiting for ME_Next_B1 auto-load from main menu");
                return;
            }

            if (NextBatch1MigEnabled)
            {
                Info("nextb1mig armed; waiting for ME_Next_Mig auto-load from main menu");
                return;
            }

            if (NextBatch2Enabled)
            {
                AsfrNextBatch2Runner.Begin();
                return;
            }

            if (NextBatch2ReloadEnabled)
            {
                Info("nextb2reload armed; waiting for ME_Next_B2 auto-load from main menu");
                return;
            }

            if (NextBatch1P0Enabled)
            {
                AsfrNextBatch1P0Runner.Begin();
                return;
            }

            if (NextBatch1P0ReloadEnabled)
            {
                Info("nextb1p0reload armed; waiting for ME_Next_B1P0 auto-load from main menu");
                return;
            }

            if (NextBatch3Enabled)
            {
                AsfrNextBatch3Runner.Begin();
                return;
            }

            if (NextBatch3ReloadEnabled)
            {
                Info("nextb3reload armed; waiting for ME_Next_B3 auto-load from main menu");
                return;
            }

            if (NextBatch4Enabled)
            {
                AsfrNextBatch4Runner.Begin();
                return;
            }

            if (NextBatch4ReloadEnabled)
            {
                Info("nextb4reload armed; waiting for ME_Next_B4 auto-load from main menu");
                return;
            }

            if (NextBatch4Reload2Enabled)
            {
                Info("nextb4reload2 armed; waiting for ME_Next_B4_R2 auto-load from main menu");
                return;
            }

            if (M33Enabled)
            {
                AsfrM33TraceRunner.Begin();
                return;
            }

            if (B10Enabled)
            {
                AsfrB10Runner.Begin();
                return;
            }

            if (B11Enabled)
            {
                AsfrB11Runner.Begin();
                return;
            }

            if (B12Enabled)
            {
                AsfrB12Runner.Begin();
                return;
            }

            if (B2Enabled)
            {
                AsfrB2Runner.Begin();
                return;
            }

            if (B3ProbeEnabled)
            {
                AsfrB3ProbeRunner.Begin();
                return;
            }

            if (B3Enabled)
            {
                AsfrB3Runner.Begin();
                return;
            }

            if (M33ReloadEnabled)
            {
                Info("m33reload armed; waiting for ME_ASFR_M33 auto-load from main menu");
                return;
            }

            if (M31Enabled)
            {
                AsfrM31Runner.Begin();
                return;
            }

            if (M31ReloadEnabled)
            {
                Info("m31reload armed; waiting for ME_ASFR_M31 auto-load from main menu");
                return;
            }

            if (M32Enabled)
            {
                AsfrM32StatueRunner.Begin();
                return;
            }

            if (M32ReloadEnabled)
            {
                Info("m32reload armed; waiting for ME_ASFR_M32 auto-load from main menu");
                return;
            }

            if (GrenadeEnabled)
            {
                AsfrGrenadeRunner.Begin();
                return;
            }

            if (GrenadeReloadEnabled)
            {
                Info("grenade-reload armed; waiting for ME_ASFR_Grenade auto-load from main menu");
                return;
            }

            if (GrenadeOldSaveEnabled)
            {
                Info("grenade-oldsave armed; waiting for ME_ASFR_Grenade_Old auto-load from main menu");
                return;
            }

            if (Fix34AEnabled)
            {
                AsfrFix34Runner.BeginA();
                return;
            }

            if (Fix34GearEnabled)
            {
                AsfrFix34GearRunner.Begin();
                return;
            }

            if (Fix34GearReloadEnabled)
            {
                Info("fix34-gear-reload armed; waiting for ME_Fix34_Gear auto-load from main menu");
                return;
            }

            if (Fix34GearOldSaveEnabled)
            {
                Info("fix34-gear-oldsave armed; waiting for ME_Fix34_Gear_Old auto-load from main menu");
                return;
            }

            if (M34PrepEnabled)
            {
                AsfrM34PrepRunner.Begin();
                return;
            }

            if (M34MainEnabled)
            {
                AsfrM34ReclamationRunner.BeginMain();
                return;
            }

            if (M34ReloadEnabled)
            {
                Info("m34-reload armed; waiting for ME_M34_Main auto-load");
                return;
            }

            if (M34FaultsEnabled)
            {
                AsfrM34ReclamationRunner.BeginFaults();
                return;
            }

            if (M34FaultsReloadEnabled)
            {
                Info("m34-faults-reload armed; waiting for ME_M34_Faults auto-load");
                return;
            }

            if (M380LiveEnabled)
            {
                AsfrM380And36ERunner.BeginLive();
                return;
            }

            if (M380ReloadEnabled)
            {
                Info("m38-0-reload armed; waiting for ME_M380_PostTheft auto-load");
                return;
            }

            if (M380RLiveEnabled)
            {
                AsfrM380RRunner.BeginLive();
                return;
            }

            if (M380RReload1Enabled)
            {
                Info("m38-0r-reload1 armed; waiting for ME_M380R_Stolen auto-load");
                return;
            }

            if (M380RReload2Enabled)
            {
                Info("m38-0r-reload2 armed; waiting for ME_M380R_Returned auto-load");
                return;
            }

            if (R2NeonSuppEnabled)
            {
                AsfrR2NeonSuppRunner.Begin();
                return;
            }

            if (Visual36VEnabled)
            {
                AsfrVisual36VRunner.Begin();
                return;
            }

            if (R3LiveEnabled)
            {
                AsfrR3IntegratedRunner.BeginLive();
                return;
            }

            if (R3Cold1Enabled)
            {
                AsfrR3IntegratedRunner.BeginCold1();
                return;
            }

            if (R4IntLiveEnabled)
            {
                AsfrR4IntegratedRunner.BeginLive();
                return;
            }

            if (R4IntCold1Enabled)
            {
                AsfrR4IntegratedRunner.BeginCold1();
                return;
            }

            if (R4IntCold2Enabled)
            {
                AsfrR4IntegratedRunner.BeginCold2();
                return;
            }

            if (M37EProbeEnabled)
            {
                AsfrM37EProbeRunner.Begin();
                return;
            }

            if (R5SuppLiveEnabled)
            {
                AsfrR5SuppRunner.BeginLive();
                return;
            }

            if (R6ZhDiagEnabled)
            {
                AsfrR6ProbeRunner.Begin();
                return;
            }

            if (R6AnimalReclaimEnabled)
            {
                AsfrR6AnimalReclaimProbe.Begin();
                return;
            }

            if (R6RingLiveEnabled)
            {
                AsfrR6RingRunner.BeginLive();
                return;
            }

            if (R7LiveEnabled)
            {
                AsfrR7IntegratedRunner.BeginLive();
                return;
            }

            if (R7EnEnabled)
            {
                AsfrR7IntegratedRunner.BeginEn();
                return;
            }

            if (R8LiveEnabled)
            {
                AsfrR8IntegratedRunner.BeginLive();
                return;
            }

            if (R8EnEnabled)
            {
                AsfrR8IntegratedRunner.BeginEn();
                return;
            }

            if (R9SosLive1Enabled)
            {
                AsfrR9SosRunner.BeginS01Live1();
                return;
            }

            if (R9SosBranchesEnabled)
            {
                AsfrR9SosRunner.BeginBranchesZH();
                return;
            }

            if (R9SosEnEnabled)
            {
                AsfrR9SosRunner.BeginEn();
                return;
            }

            if (Alpha2LiveEnabled)
            {
                AsfrAlpha2Runner.BeginLive();
                return;
            }

            if (Alpha3LiveEnabled)
            {
                AsfrAlpha3Runner.BeginLive();
                return;
            }

            if (Fix2LiveEnabled)
            {
                AsfrFix2Runner.BeginLive();
                return;
            }

            step = Step.WaitForPawn;
            Info("new game armed; looking for a healthy awake eligible adult colonist");
        }

        public static void LoadedGame()
        {
            if (!Enabled)
            {
                return;
            }

            if (M2ReloadEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                }

                AsfrM2SuiteRunner.OnLoadedGame();
                return;
            }

            if (M3Batch1ReloadEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                }

                AsfrM3Batch1Runner.OnLoadedGame();
                return;
            }

            if (M3Batch3ReloadEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                }

                AsfrM3Batch3Runner.OnLoadedGame();
                return;
            }

            if (NextBatch1ReloadEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                AsfrNextBatch1Runner.OnLoadedGame();
                return;
            }

            if (NextBatch1MigEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                AsfrNextBatch1Runner.OnLoadedMigGame();
                return;
            }

            if (NextBatch2ReloadEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                AsfrNextBatch2Runner.OnLoadedGame();
                return;
            }

            if (NextBatch1P0ReloadEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                AsfrNextBatch1P0Runner.OnLoadedGame();
                return;
            }

            if (NextBatch3ReloadEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                AsfrNextBatch3Runner.OnLoadedGame();
                return;
            }

            if (NextBatch4ReloadEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                AsfrNextBatch4Runner.OnLoadedGame();
                return;
            }

            if (NextBatch4Reload2Enabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                AsfrNextBatch4Runner.OnLoadedGame2();
                return;
            }

            if (M33ReloadEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                AsfrM33TraceRunner.OnLoadedGame();
                return;
            }

            if (B10ReloadEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                AsfrB10Runner.OnLoadedGame();
                return;
            }

            if (B11ReloadEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                AsfrB11Runner.OnLoadedGame();
                return;
            }

            if (B12ReloadEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                AsfrB12Runner.OnLoadedGame();
                return;
            }

            if (B2ReloadEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                AsfrB2Runner.OnLoadedGame();
                return;
            }

            if (M31ReloadEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                }

                AsfrM31Runner.OnLoadedGame();
                return;
            }

            if (M32ReloadEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                }

                AsfrM32StatueRunner.OnLoadedGame();
                return;
            }

            if (GrenadeReloadEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                }

                AsfrGrenadeRunner.OnLoadedGame();
                return;
            }

            if (GrenadeOldSaveEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                }

                AsfrGrenadeRunner.OnLoadedOldSave();
                return;
            }

            if (Fix34AReloadEnabled)
            {
                started = true;
                active = true;
                AsfrFix34Runner.OnLoadedAReload();
                return;
            }

            if (Fix34AReproEnabled)
            {
                started = true;
                active = true;
                AsfrFix34Runner.OnLoadedARepro();
                return;
            }

            if (Fix34AReproReloadEnabled)
            {
                started = true;
                active = true;
                AsfrFix34Runner.OnLoadedAReproReload();
                return;
            }

            if (Fix34BReproEnabled)
            {
                started = true;
                active = true;
                AsfrFix34Runner.OnLoadedBRepro();
                return;
            }

            if (Fix34GearReloadEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                AsfrFix34GearRunner.OnLoadedGame();
                return;
            }

            if (Fix34GearOldSaveEnabled)
            {
                started = true;
                active = true;
                if (Find.TickManager != null) Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                AsfrFix34GearRunner.OnLoadedOldSave();
                return;
            }

            if (M34ReloadEnabled)
            {
                started = true;
                active = true;
                AsfrM34ReclamationRunner.OnLoadedReload();
                return;
            }

            if (M34FaultsReloadEnabled)
            {
                started = true;
                active = true;
                AsfrM34ReclamationRunner.OnLoadedFaultsReload();
                return;
            }

            if (M380ReloadEnabled)
            {
                started = true;
                active = true;
                AsfrM380And36ERunner.OnLoadedReload();
                return;
            }

            if (M380RReload1Enabled)
            {
                started = true;
                active = true;
                AsfrM380RRunner.OnLoadedReload1();
                return;
            }

            if (M380RReload2Enabled)
            {
                started = true;
                active = true;
                AsfrM380RRunner.OnLoadedReload2();
                return;
            }

            if (R3Cold1Enabled)
            {
                started = true;
                active = true;
                AsfrR3IntegratedRunner.BeginCold1();
                AsfrR3IntegratedRunner.OnCold1Loaded();
                return;
            }

            if (R4IntCold1Enabled)
            {
                started = true;
                active = true;
                AsfrR4IntegratedRunner.BeginCold1();
                AsfrR4IntegratedRunner.OnColdLoaded();
                return;
            }

            if (R4IntCold2Enabled)
            {
                started = true;
                active = true;
                AsfrR4IntegratedRunner.BeginCold2();
                AsfrR4IntegratedRunner.OnColdLoaded();
                return;
            }

            if (R5SuppCold1Enabled)
            {
                started = true;
                active = true;
                AsfrR5SuppRunner.BeginCold1();
                AsfrR5SuppRunner.OnColdLoaded();
                return;
            }

            if (R6RingCold1Enabled)
            {
                started = true;
                active = true;
                AsfrR6RingRunner.BeginCold1();
                AsfrR6RingRunner.OnColdLoaded();
                return;
            }

            if (R6RingCold2Enabled)
            {
                started = true;
                active = true;
                AsfrR6RingRunner.BeginCold2();
                AsfrR6RingRunner.OnColdLoaded();
                return;
            }

            if (R7Cold1Enabled)
            {
                started = true;
                active = true;
                AsfrR7IntegratedRunner.BeginCold1();
                AsfrR7IntegratedRunner.OnColdLoaded();
                return;
            }

            if (R7Cold2Enabled)
            {
                started = true;
                active = true;
                AsfrR7IntegratedRunner.BeginCold2();
                AsfrR7IntegratedRunner.OnColdLoaded();
                return;
            }

            if (R8Cold1Enabled)
            {
                started = true;
                active = true;
                AsfrR8IntegratedRunner.BeginCold1();
                AsfrR8IntegratedRunner.OnColdLoaded();
                return;
            }

            if (R8Cold2Enabled)
            {
                started = true;
                active = true;
                AsfrR8IntegratedRunner.BeginCold2();
                AsfrR8IntegratedRunner.OnColdLoaded();
                return;
            }

            if (R9SosColdAEnabled)
            {
                started = true;
                active = true;
                AsfrR9SosRunner.BeginColdA();
                AsfrR9SosRunner.OnColdLoaded();
                return;
            }

            if (R9SosColdBEnabled)
            {
                started = true;
                active = true;
                AsfrR9SosRunner.BeginColdB();
                AsfrR9SosRunner.OnColdLoaded();
                return;
            }

            if (Alpha2ReloadEnabled)
            {
                started = true;
                active = true;
                AsfrAlpha2Runner.BeginReload();
                AsfrAlpha2Runner.OnColdLoaded();
                return;
            }

            if (Alpha2LegacyReloadEnabled)
            {
                started = true;
                active = true;
                AsfrAlpha2Runner.BeginLegacyReload();
                AsfrAlpha2Runner.OnColdLoaded();
                return;
            }

            if (Alpha3ReloadEnabled)
            {
                started = true;
                active = true;
                AsfrAlpha3Runner.BeginReload();
                AsfrAlpha3Runner.OnColdLoaded();
                return;
            }

            if (Alpha3LegacyReloadEnabled)
            {
                started = true;
                active = true;
                AsfrAlpha3Runner.BeginLegacyReload();
                AsfrAlpha3Runner.OnColdLoaded();
                return;
            }

            if (Fix2ReloadEnabled)
            {
                started = true;
                active = true;
                AsfrFix2Runner.BeginReload();
                AsfrFix2Runner.OnColdLoaded();
                return;
            }
        }

        public static void Tick()
        {
            if (!Enabled || !active)
            {
                return;
            }

            if (LifecycleEnabled)
            {
                AsfrLifecycleRunner.Tick();
                return;
            }

            if (VisualEnabled)
            {
                AsfrVisualRunner.Tick();
                return;
            }

            if (VisualEdgeEnabled)
            {
                AsfrVisualEdgeRunner.Tick();
                return;
            }

            if (M2SuiteEnabled)
            {
                AsfrM2SuiteRunner.Tick();
                return;
            }

            if (M2ReloadEnabled)
            {
                AsfrM2SuiteRunner.TickReload();
                return;
            }

            if (M3Batch1Enabled)
            {
                AsfrM3Batch1Runner.Tick();
                return;
            }

            if (M3Batch1ReloadEnabled)
            {
                AsfrM3Batch1Runner.TickReload();
                return;
            }

            if (M3Batch2Enabled)
            {
                AsfrM3Batch2Runner.Tick();
                return;
            }

            if (M3Batch3Enabled)
            {
                AsfrM3Batch3Runner.Tick();
                return;
            }

            if (M3Batch3ReloadEnabled)
            {
                AsfrM3Batch3Runner.TickReload();
                return;
            }

            if (NextBatch1Enabled)
            {
                AsfrNextBatch1Runner.Tick();
                return;
            }

            if (NextBatch1ReloadEnabled)
            {
                AsfrNextBatch1Runner.TickReload();
                return;
            }

            if (NextBatch1MigEnabled)
            {
                AsfrNextBatch1Runner.TickMig();
                return;
            }

            if (NextBatch2Enabled)
            {
                AsfrNextBatch2Runner.Tick();
                return;
            }

            if (NextBatch2ReloadEnabled)
            {
                AsfrNextBatch2Runner.TickReload();
                return;
            }

            if (NextBatch1P0Enabled)
            {
                AsfrNextBatch1P0Runner.Tick();
                return;
            }

            if (NextBatch1P0ReloadEnabled)
            {
                AsfrNextBatch1P0Runner.TickReload();
                return;
            }

            if (NextBatch3Enabled)
            {
                AsfrNextBatch3Runner.Tick();
                return;
            }

            if (NextBatch3ReloadEnabled)
            {
                AsfrNextBatch3Runner.TickReload();
                return;
            }

            if (NextBatch4Enabled)
            {
                AsfrNextBatch4Runner.Tick();
                return;
            }

            if (NextBatch4ReloadEnabled)
            {
                AsfrNextBatch4Runner.TickReload();
                return;
            }

            if (NextBatch4Reload2Enabled)
            {
                AsfrNextBatch4Runner.TickReload2();
                return;
            }

            if (M33Enabled)
            {
                AsfrM33TraceRunner.Tick();
                return;
            }

            if (M33ReloadEnabled)
            {
                AsfrM33TraceRunner.TickReload();
                return;
            }

            if (B10Enabled)
            {
                AsfrB10Runner.Tick();
                return;
            }

            if (B10ReloadEnabled)
            {
                AsfrB10Runner.TickReload();
                return;
            }

            if (B11Enabled)
            {
                AsfrB11Runner.Tick();
                return;
            }

            if (B11ReloadEnabled)
            {
                AsfrB11Runner.TickReload();
                return;
            }

            if (B12Enabled)
            {
                AsfrB12Runner.Tick();
                return;
            }

            if (B12ReloadEnabled)
            {
                AsfrB12Runner.TickReload();
                return;
            }

            if (B2Enabled)
            {
                AsfrB2Runner.Tick();
                return;
            }

            if (B2ReloadEnabled)
            {
                AsfrB2Runner.TickReload();
                return;
            }

            if (B3ProbeEnabled)
            {
                AsfrB3ProbeRunner.Tick();
                return;
            }

            if (B3Enabled)
            {
                AsfrB3Runner.Tick();
                return;
            }

            if (M31Enabled)
            {
                AsfrM31Runner.Tick();
                return;
            }

            if (M31ReloadEnabled)
            {
                AsfrM31Runner.TickReload();
                return;
            }

            if (M32Enabled)
            {
                AsfrM32StatueRunner.Tick();
                return;
            }

            if (M32ReloadEnabled)
            {
                AsfrM32StatueRunner.TickReload();
                return;
            }

            if (GrenadeEnabled)
            {
                AsfrGrenadeRunner.Tick();
                return;
            }

            if (GrenadeReloadEnabled)
            {
                AsfrGrenadeRunner.TickReload();
                return;
            }

            if (GrenadeOldSaveEnabled)
            {
                AsfrGrenadeRunner.TickOldSave();
                return;
            }

            if (Fix34AEnabled)
            {
                AsfrFix34Runner.TickA();
                return;
            }

            if (Fix34AReproEnabled)
            {
                AsfrFix34Runner.TickARepro();
                return;
            }

            if (Fix34BReproEnabled)
            {
                AsfrFix34Runner.TickBRepro();
                return;
            }

            if (Fix34GearEnabled)
            {
                AsfrFix34GearRunner.Tick();
                return;
            }

            if (Fix34GearReloadEnabled)
            {
                AsfrFix34GearRunner.TickReload();
                return;
            }

            if (Fix34GearOldSaveEnabled)
            {
                AsfrFix34GearRunner.TickOldSave();
                return;
            }

            if (M34PrepEnabled)
            {
                AsfrM34PrepRunner.Tick();
                return;
            }

            if (M34MainEnabled)
            {
                AsfrM34ReclamationRunner.TickMain();
                return;
            }

            if (M34ReloadEnabled)
            {
                AsfrM34ReclamationRunner.TickReload();
                return;
            }

            if (M34FaultsEnabled)
            {
                AsfrM34ReclamationRunner.TickFaults();
                return;
            }

            if (M34FaultsReloadEnabled)
            {
                AsfrM34ReclamationRunner.TickFaultsReload();
                return;
            }

            if (M380LiveEnabled)
            {
                AsfrM380And36ERunner.TickLive();
                return;
            }

            if (M380ReloadEnabled)
            {
                AsfrM380And36ERunner.TickReload();
                return;
            }

            if (M380RLiveEnabled)
            {
                AsfrM380RRunner.TickLive();
                return;
            }

            if (M380RReload1Enabled)
            {
                AsfrM380RRunner.TickReload1();
                return;
            }

            if (M380RReload2Enabled)
            {
                AsfrM380RRunner.TickReload2();
                return;
            }

            if (R2NeonSuppEnabled)
            {
                AsfrR2NeonSuppRunner.Tick();
                return;
            }

            if (Visual36VEnabled)
            {
                AsfrVisual36VRunner.Tick();
                return;
            }

            if (R3LiveEnabled || R3Cold1Enabled)
            {
                AsfrR3IntegratedRunner.Tick();
                return;
            }

            if (R4IntLiveEnabled || R4IntCold1Enabled || R4IntCold2Enabled)
            {
                AsfrR4IntegratedRunner.Tick();
                return;
            }

            if (M37EProbeEnabled)
            {
                AsfrM37EProbeRunner.Tick();
                return;
            }

            if (R5SuppLiveEnabled || R5SuppCold1Enabled)
            {
                AsfrR5SuppRunner.Tick();
                return;
            }

            if (R6ZhDiagEnabled)
            {
                AsfrR6ProbeRunner.Tick();
                return;
            }

            if (R6AnimalReclaimEnabled)
            {
                AsfrR6AnimalReclaimProbe.Tick();
                return;
            }

            if (R6RingLiveEnabled || R6RingCold1Enabled || R6RingCold2Enabled)
            {
                AsfrR6RingRunner.Tick();
                return;
            }

            if (R7LiveEnabled || R7Cold1Enabled || R7Cold2Enabled || R7EnEnabled)
            {
                AsfrR7IntegratedRunner.Tick();
                return;
            }

            if (R8LiveEnabled || R8Cold1Enabled || R8Cold2Enabled || R8EnEnabled)
            {
                AsfrR8IntegratedRunner.Tick();
                return;
            }

            if (R9SosLive1Enabled || R9SosColdAEnabled || R9SosColdBEnabled || R9SosBranchesEnabled || R9SosEnEnabled)
            {
                AsfrR9SosRunner.Tick();
                return;
            }

            if (Alpha2LiveEnabled || Alpha2ReloadEnabled || Alpha2LegacyReloadEnabled)
            {
                AsfrAlpha2Runner.Tick();
                return;
            }

            if (Alpha3LiveEnabled || Alpha3ReloadEnabled || Alpha3LegacyReloadEnabled)
            {
                AsfrAlpha3Runner.Tick();
                return;
            }

            if (Fix2LiveEnabled || Fix2ReloadEnabled)
            {
                AsfrFix2Runner.Tick();
                return;
            }

            if (step == Step.Done)
            {
                return;
            }

            if (waitTicks > 0)
            {
                waitTicks--;
                return;
            }

            try
            {
                switch (step)
                {
                    case Step.WaitForPawn:
                        FindAndStart();
                        break;
                    case Step.AfterCatalyst:
                        AfterCatalyst();
                        break;
                    case Step.After60:
                        After60();
                        break;
                    case Step.After80:
                        After80();
                        break;
                    case Step.After100:
                        After100();
                        break;
                    case Step.AfterRemove:
                        AfterRemove();
                        break;
                    case Step.AfterRepeat:
                        AfterRepeat();
                        break;
                }
            }
            catch (Exception ex)
            {
                Fatal(ex.GetType().Name + ": " + ex.Message);
            }
        }

        public static void Update()
        {
            if (!Enabled)
            {
                return;
            }

            if (active
                && !VisualEnabled
                && !VisualEdgeEnabled
                && !M3Batch2Enabled
                && !M3Batch3Enabled
                && !NextBatch1Enabled
                && !NextBatch4Enabled
                && !NextBatch4ReloadEnabled
                && !NextBatch4Reload2Enabled
                && !M31Enabled
                && !M31ReloadEnabled
                && !M32Enabled
                && !M32ReloadEnabled
                && !GrenadeEnabled
                && !GrenadeReloadEnabled
                && !GrenadeOldSaveEnabled
                && !Fix34AnyEnabled
                && Find.TickManager != null
                && Find.TickManager.CurTimeSpeed == TimeSpeed.Paused)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            }

            if (LifecycleEnabled)
            {
                AsfrLifecycleRunner.Update();
            }

            if (VisualEnabled)
            {
                AsfrVisualRunner.Update();
            }

            if (VisualEdgeEnabled)
            {
                AsfrVisualEdgeRunner.Update();
            }

            if (M2SuiteEnabled)
            {
                AsfrM2SuiteRunner.Update();
            }

            if (M2ReloadEnabled)
            {
                AsfrM2SuiteRunner.UpdateReload();
            }

            if (M3Batch1Enabled)
            {
                AsfrM3Batch1Runner.Update();
            }

            if (M3Batch1ReloadEnabled)
            {
                AsfrM3Batch1Runner.UpdateReload();
            }

            if (M3Batch2Enabled)
            {
                AsfrM3Batch2Runner.Update();
            }

            if (M3Batch3Enabled)
            {
                AsfrM3Batch3Runner.Update();
            }

            if (M3Batch3ReloadEnabled)
            {
                AsfrM3Batch3Runner.UpdateReload();
            }

            if (NextBatch1Enabled)
            {
                AsfrNextBatch1Runner.Update();
            }

            if (NextBatch1ReloadEnabled)
            {
                AsfrNextBatch1Runner.UpdateReload();
            }

            if (NextBatch1MigEnabled)
            {
                AsfrNextBatch1Runner.UpdateMig();
            }

            if (NextBatch2Enabled)
            {
                AsfrNextBatch2Runner.Update();
            }

            if (NextBatch2ReloadEnabled)
            {
                AsfrNextBatch2Runner.UpdateReload();
            }

            if (NextBatch1P0Enabled)
            {
                AsfrNextBatch1P0Runner.Update();
            }

            if (NextBatch1P0ReloadEnabled)
            {
                AsfrNextBatch1P0Runner.UpdateReload();
            }

            if (NextBatch3Enabled)
            {
                AsfrNextBatch3Runner.Update();
            }

            if (NextBatch3ReloadEnabled)
            {
                AsfrNextBatch3Runner.UpdateReload();
            }

            if (NextBatch4Enabled)
            {
                AsfrNextBatch4Runner.Update();
            }

            if (NextBatch4ReloadEnabled)
            {
                AsfrNextBatch4Runner.UpdateReload();
            }

            if (NextBatch4Reload2Enabled)
            {
                AsfrNextBatch4Runner.UpdateReload2();
            }

            if (M33Enabled)
            {
                AsfrM33TraceRunner.Update();
            }

            if (M33ReloadEnabled)
            {
                AsfrM33TraceRunner.UpdateReload();
            }

            if (B10Enabled)
            {
                AsfrB10Runner.Update();
            }

            if (B10ReloadEnabled)
            {
                AsfrB10Runner.UpdateReload();
            }

            if (B11Enabled)
            {
                AsfrB11Runner.Update();
            }

            if (B11ReloadEnabled)
            {
                AsfrB11Runner.UpdateReload();
            }

            if (B12Enabled)
            {
                AsfrB12Runner.Update();
            }

            if (B12ReloadEnabled)
            {
                AsfrB12Runner.UpdateReload();
            }

            if (B2Enabled)
            {
                AsfrB2Runner.Update();
            }

            if (B2ReloadEnabled)
            {
                AsfrB2Runner.UpdateReload();
            }

            if (B3ProbeEnabled)
            {
                AsfrB3ProbeRunner.Update();
            }

            if (B3Enabled)
            {
                AsfrB3Runner.Update();
            }

            if (M31Enabled)
            {
                AsfrM31Runner.Update();
            }

            if (M31ReloadEnabled)
            {
                AsfrM31Runner.UpdateReload();
            }

            if (M32Enabled)
            {
                AsfrM32StatueRunner.Update();
            }

            if (M32ReloadEnabled)
            {
                AsfrM32StatueRunner.UpdateReload();
            }

            if (GrenadeEnabled)
            {
                AsfrGrenadeRunner.Update();
            }

            if (GrenadeReloadEnabled)
            {
                AsfrGrenadeRunner.UpdateReload();
            }

            if (GrenadeOldSaveEnabled)
            {
                AsfrGrenadeRunner.UpdateOldSave();
            }

            if (Fix34AnyEnabled)
            {
                AsfrFix34Runner.Update();
            }

            if (Fix34GearEnabled)
            {
                AsfrFix34GearRunner.Update();
            }

            if (Fix34GearReloadEnabled)
            {
                AsfrFix34GearRunner.UpdateReload();
            }

            if (Fix34GearOldSaveEnabled)
            {
                AsfrFix34GearRunner.UpdateOldSave();
            }

            if (M34MainEnabled)
            {
                AsfrM34ReclamationRunner.Update();
            }

            if (M34ReloadEnabled)
            {
                AsfrM34ReclamationRunner.UpdateReload();
            }

            if (M34FaultsEnabled)
            {
                AsfrM34ReclamationRunner.UpdateFaults();
            }

            if (M34FaultsReloadEnabled)
            {
                AsfrM34ReclamationRunner.UpdateFaultsReload();
            }

            if (M380LiveEnabled)
            {
                AsfrM380And36ERunner.UpdateLive();
            }

            if (M380ReloadEnabled)
            {
                AsfrM380And36ERunner.UpdateReload();
            }

            if (M380RLiveEnabled)
            {
                AsfrM380RRunner.UpdateLive();
            }

            if (M380RReload1Enabled)
            {
                AsfrM380RRunner.UpdateReload1();
            }

            if (M380RReload2Enabled)
            {
                AsfrM380RRunner.UpdateReload2();
            }

            if (R2NeonSuppEnabled)
            {
                AsfrR2NeonSuppRunner.Update();
            }

            if (Visual36VEnabled)
            {
                AsfrVisual36VRunner.Update();
            }

            if (R3LiveEnabled || R3Cold1Enabled)
            {
                AsfrR3IntegratedRunner.Update();
            }

            if (R4IntLiveEnabled || R4IntCold1Enabled || R4IntCold2Enabled)
            {
                AsfrR4IntegratedRunner.Update();
            }

            if (M37EProbeEnabled)
            {
                AsfrM37EProbeRunner.Update();
            }

            if (R5SuppLiveEnabled || R5SuppCold1Enabled)
            {
                AsfrR5SuppRunner.Update();
            }

            if (R6ZhDiagEnabled)
            {
                AsfrR6ProbeRunner.Update();
            }

            if (R6AnimalReclaimEnabled)
            {
                AsfrR6AnimalReclaimProbe.Update();
            }

            if (R6RingLiveEnabled || R6RingCold1Enabled || R6RingCold2Enabled)
            {
                AsfrR6RingRunner.Update();
            }

            if (R7LiveEnabled || R7Cold1Enabled || R7Cold2Enabled || R7EnEnabled)
            {
                AsfrR7IntegratedRunner.Update();
            }

            if (R8LiveEnabled || R8Cold1Enabled || R8Cold2Enabled || R8EnEnabled)
            {
                AsfrR8IntegratedRunner.Update();
            }

            if (R9SosLive1Enabled || R9SosColdAEnabled || R9SosColdBEnabled || R9SosBranchesEnabled || R9SosEnEnabled)
            {
                AsfrR9SosRunner.Update();
            }

            if (Alpha2LiveEnabled || Alpha2ReloadEnabled || Alpha2LegacyReloadEnabled)
            {
                AsfrAlpha2Runner.Update();
            }

            if (Alpha3LiveEnabled || Alpha3ReloadEnabled || Alpha3LegacyReloadEnabled)
            {
                AsfrAlpha3Runner.Update();
            }

            if (Fix2LiveEnabled || Fix2ReloadEnabled)
            {
                AsfrFix2Runner.Update();
            }

            if (quitFrames >= 0)
            {
                if (quitFrames-- == 0)
                {
                    Application.Quit();
                }
            }
        }

        private static void FindAndStart()
        {
            if (Find.TickManager == null)
            {
                waitTicks = 10;
                return;
            }

            int now = Find.TickManager.TicksGame;
            if (selectionDeadline <= 0)
            {
                selectionDeadline = now + SelectionTimeoutTicks;
            }

            Pawn found = FindPawn();
            if (found == null)
            {
                if (now >= selectionDeadline)
                {
                    Skip("no healthy awake eligible adult colonist");
                    return;
                }

                waitTicks = 10;
                return;
            }

            pawn = found;
            comp = pawn.GetComp<Comp_MindExpansion>();
            baseMoving = Level(PawnCapacityDefOf.Moving);
            baseManipulation = Level(PawnCapacityDefOf.Manipulation);
            baseTalking = Level(PawnCapacityDefOf.Talking);
            baseConsciousness = Level(PawnCapacityDefOf.Consciousness);
            Info("selected " + pawn.LabelShort
                + " baseline moving=" + F(baseMoving)
                + " manipulation=" + F(baseManipulation)
                + " talking=" + F(baseTalking)
                + " consciousness=" + F(baseConsciousness));
            MindExpansionEvents.OnSurfaceSealed += OnSurfaceSealed;
            CheckRecipes();
            ApplyCatalystOutcome();
            if (!AsfrApi.TryGet(pawn, out hediff))
            {
                Fatal("catalyst outcome did not create MEASFR_Solidification");
                return;
            }

            string key = Monologue();
            Info("catalyst outcome severity=" + F(hediff.Severity)
                + " repeat=" + hediff.IsRepeatExposure
                + " monologue=" + key);
            Check(Near(hediff.Severity, 0.15f), "catalyst outcome severity 0.15");
            Check(!hediff.IsRepeatExposure, "first contact is First");
            Check(key.Contains("_First_"), "first contact monologue is First");
            waitTicks = StageTicks;
            step = Step.AfterCatalyst;
        }

        private static void AfterCatalyst()
        {
            LogStage("15%", 0.85f, 0.90f, 1.00f, false, false, 0, "_First_");
            bool tendableBefore = hediff.TendableNow(false);
            float resistanceBefore = hediff.Resistance;
            hediff.Tended(0.5f, 1f, 0);
            bool tendableAfter = hediff.TendableNow(false);
            float resistanceAfter = hediff.Resistance;
            Info("tended quality=0.50 tendableBefore=" + tendableBefore
                + " tendableAfter=" + tendableAfter
                + " resistanceBefore=" + F(resistanceBefore)
                + " resistanceAfter=" + F(resistanceAfter));
            Check(tendableBefore, "TendableNow(false) before care is true");
            Check(!tendableAfter, "12-hour cooldown after Tended");
            Check(resistanceAfter > resistanceBefore, "Tended raises resistance");
            ApplyStage(0.60f);
            waitTicks = StageTicks;
            step = Step.After60;
        }

        private static void After60()
        {
            LogStage("60%", 0.45f, 0.55f, 0.75f, false, false, 0, null);
            ApplyStage(0.80f);
            waitTicks = StageTicks;
            step = Step.After80;
        }

        private static void After80()
        {
            LogStage("80%", 0.10f, 0.15f, 0.30f, true, false, 0, null);
            ApplyStage(1.00f);
            waitTicks = StageTicks;
            step = Step.After100;
        }

        private static void After100()
        {
            LogStage("100%", 0f, 0f, 0f, true, true, 1, "_Sealed_");
            bool tendableAtSeal = hediff.TendableNow(false);
            Info("fully sealed tendable=" + tendableAtSeal);
            Check(!tendableAtSeal, "sealed rejects normal care");

            bool first = AsfrApi.BeginAntidoteRecovery(pawn);
            bool recovering = hediff.IsRecovering;
            bool second = AsfrApi.BeginAntidoteRecovery(pawn);
            Info("antidote first=" + first + " recovering=" + recovering + " second=" + second);
            Check(first && recovering && !second, "single antidote effect and repeat rejected");

            bool removed = AsfrApi.Remove(pawn);
            Info("removed=" + removed);
            Check(removed, "condition removed after recovery start");
            if (!removed)
            {
                Fatal("remove failed");
                return;
            }

            waitTicks = StageTicks;
            step = Step.AfterRemove;
        }

        private static void AfterRemove()
        {
            Hediff_AsfrSolidification absent;
            bool present = AsfrApi.TryGet(pawn, out absent);
            Info("after removal present=" + present);
            Check(!present, "condition stays removed");
            ApplyCatalystOutcome();
            waitTicks = StageTicks;
            step = Step.AfterRepeat;
        }

        private static void AfterRepeat()
        {
            if (!AsfrApi.TryGet(pawn, out hediff))
            {
                Fatal("second catalyst outcome did not create MEASFR_Solidification");
                return;
            }

            string key = Monologue();
            Info("repeat contact severity=" + F(hediff.Severity)
                + " repeat=" + hediff.IsRepeatExposure
                + " prior=" + hediff.PriorExposureCount
                + " monologue=" + key);
            Check(Near(hediff.Severity, 0.15f), "repeat contact severity 0.15");
            Check(hediff.IsRepeatExposure, "second contact is Repeat");
            Check(key.Contains("_Repeat_"), "repeat monologue");
            Check(sealedCount == 1, "seal notification stayed single");
            AsfrApi.Remove(pawn);
            Finish(failed ? "FAIL" : "PASS");
        }

        private static void LogStage(
            string label,
            float movingFactor,
            float manipulationFactor,
            float talkingFactor,
            bool expectedDowned,
            bool expectedRestricted,
            int expectedSealed,
            string requiredMonologuePart)
        {
            float moving = Level(PawnCapacityDefOf.Moving);
            float manipulation = Level(PawnCapacityDefOf.Manipulation);
            float talking = Level(PawnCapacityDefOf.Talking);
            float consciousness = Level(PawnCapacityDefOf.Consciousness);
            bool downed = pawn.Downed;
            bool restricted = comp.IsActionRestricted;
            string key = Monologue();
            Info("stage " + label
                + " moving=" + F(moving)
                + " manipulation=" + F(manipulation)
                + " talking=" + F(talking)
                + " consciousness=" + F(consciousness)
                + " downed=" + downed
                + " restricted=" + restricted
                + " sealed=" + sealedCount
                + " monologue=" + key);
            Check(Near(moving, baseMoving * movingFactor), label + " Moving");
            Check(Near(manipulation, baseManipulation * manipulationFactor), label + " Manipulation");
            Check(Near(talking, baseTalking * talkingFactor), label + " Talking");
            Check(Near(consciousness, baseConsciousness), label + " Consciousness unchanged");
            Check(downed == expectedDowned, label + " Downed");
            Check(restricted == expectedRestricted, label + " action restriction");
            Check(sealedCount == expectedSealed, label + " seal notifications");
            Check(key != "(null)" && !string.IsNullOrEmpty(key), label + " current monologue");
            if (!string.IsNullOrEmpty(requiredMonologuePart))
            {
                Check(key.Contains(requiredMonologuePart), label + " monologue " + requiredMonologuePart);
            }
        }

        private static void ApplyStage(float severity)
        {
            if (!AsfrApi.TryGet(pawn, out hediff))
            {
                throw new InvalidOperationException("missing hediff before stage " + F(severity));
            }

            if (!AsfrApi.Apply(
                pawn,
                hediff.MaterialDefName,
                severity,
                AsfrSolidificationRules.SourceOtherKey,
                true))
            {
                throw new InvalidOperationException("stage apply failed " + F(severity));
            }
        }

        private static void ApplyCatalystOutcome()
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail("MEASFR_CatalystVial");
            if (def == null
                || def.ingestible == null
                || def.ingestible.outcomeDoers == null
                || def.ingestible.outcomeDoers.Count == 0)
            {
                throw new InvalidOperationException("catalyst vial outcome doers missing");
            }

            if (catalyst == null)
            {
                catalyst = ThingMaker.MakeThing(def);
            }

            for (int i = 0; i < def.ingestible.outcomeDoers.Count; i++)
            {
                IngestionOutcomeDoer doer = def.ingestible.outcomeDoers[i];
                if (doer != null)
                {
                    doer.DoIngestionOutcome(pawn, catalyst, 1);
                }
            }
        }

        private static void CheckRecipes()
        {
            bool catalystRecipe = ContainsRecipe(
                DefDatabase<ThingDef>.GetNamedSilentFail("CraftingSpot"),
                AsfrSolidificationRules.CatalystGeneralRecipeDefName);
            bool catalystRecipeLab = ContainsRecipe(
                DefDatabase<ThingDef>.GetNamedSilentFail("DrugLab"),
                AsfrSolidificationRules.CatalystGeneralRecipeDefName);
            bool legacyHidden = !ContainsRecipe(
                DefDatabase<ThingDef>.GetNamedSilentFail("CraftingSpot"),
                AsfrSolidificationRules.CatalystRecipeDefName);
            bool antidoteRecipe = ContainsRecipe(
                DefDatabase<ThingDef>.GetNamedSilentFail("DrugLab"),
                "MEASFR_ResonanceAntidoteRecipe");
            bool surgeryRecipe = ContainsRecipe(
                pawn.def,
                "MEASFR_AdministerResonanceAntidote");
            Info("recipes craftingSpot=" + catalystRecipe
                + " drugLab=" + antidoteRecipe
                + " pawn=" + surgeryRecipe);
            Check(catalystRecipe && catalystRecipeLab && legacyHidden,
                "CraftingSpot/DrugLab AllRecipes contain only the general catalyst recipe (legacy marble hidden)");
            Check(antidoteRecipe, "DrugLab AllRecipes contains antidote recipe");
            Check(surgeryRecipe, "pawn AllRecipes contains surgery recipe");
        }

        private static bool ContainsRecipe(ThingDef def, string recipeName)
        {
            if (def == null || def.AllRecipes == null)
            {
                return false;
            }

            List<RecipeDef> recipes = def.AllRecipes;
            for (int i = 0; i < recipes.Count; i++)
            {
                if (recipes[i] != null && recipes[i].defName == recipeName)
                {
                    return true;
                }
            }

            return false;
        }

        private static Pawn FindPawn()
        {
            Map map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null)
            {
                return null;
            }

            foreach (Pawn candidate in map.mapPawns.FreeColonistsSpawned)
            {
                if (!IsEligibleTestPawn(candidate))
                {
                    continue;
                }

                return candidate;
            }

            return null;
        }

        private static bool IsEligibleTestPawn(Pawn candidate)
        {
            if (candidate == null || !candidate.IsColonist)
            {
                return false;
            }

            if (!MindExpansionEligibility.IsEligibleAdult(candidate))
            {
                return false;
            }

            if (candidate.Dead || candidate.Downed || candidate.InMentalState)
            {
                return false;
            }

            if (candidate.health == null
                || candidate.health.hediffSet == null
                || candidate.health.capacities == null
                || !candidate.health.capacities.CanBeAwake)
            {
                return false;
            }

            // RJW also represents normal anatomy with hediffs. Check the tested capacities instead.
            var caps = candidate.health.capacities;
            if (candidate.health.InPainShock
                || caps.GetLevel(PawnCapacityDefOf.Moving) < 0.99f
                || caps.GetLevel(PawnCapacityDefOf.Manipulation) < 0.99f
                || caps.GetLevel(PawnCapacityDefOf.Talking) < 0.99f
                || caps.GetLevel(PawnCapacityDefOf.Consciousness) < 0.99f
                || candidate.health.hediffSet.hediffs.Any(h => h is IMindExpansionSymptom))
            {
                return false;
            }

            var mind = candidate.GetComp<Comp_MindExpansion>();
            return mind != null && !mind.IsActionRestricted && !mind.IsLucidObserver;
        }

        public static Pawn FindPawnForVisual()
        {
            Map map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
            if (map == null)
            {
                return null;
            }

            Pawn best = null;
            int bestScore = -1;
            foreach (Pawn candidate in map.mapPawns.FreeColonistsSpawned)
            {
                if (!IsEligibleTestPawn(candidate))
                {
                    continue;
                }

                int score = 0;
                if (PawnUtility.GetPosture(candidate) == PawnPosture.Standing)
                {
                    score += 100;
                }

                if (RestUtility.Awake(candidate))
                {
                    score += 20;
                }

                if (!RestUtility.InBed(candidate))
                {
                    score += 20;
                }

                if (candidate.apparel != null && candidate.apparel.WornApparelCount > 0)
                {
                    score += 20;
                }

                if (candidate.apparel != null && candidate.apparel.AnyClothing)
                {
                    score += 30;
                }

                if (map.roofGrid != null && !map.roofGrid.Roofed(candidate.Position))
                {
                    score += 10;
                }

                if (candidate.Position.Standable(map))
                {
                    score += 10;
                }

                if (score > bestScore)
                {
                    best = candidate;
                    bestScore = score;
                }
            }

            return best;
        }

        public static Pawn FindPawnForLifecycle()
        {
            return FindPawn();
        }

        public static void EndLifecycle()
        {
            if (!LifecycleEnabled)
            {
                return;
            }

            active = false;
            finished = true;
            step = Step.Done;
            quitFrames = 5;
        }

        public static void EndVisual()
        {
            if (!VisualEnabled)
            {
                return;
            }

            active = false;
            finished = true;
            step = Step.Done;
            quitFrames = 5;
        }

        public static void EndVisualEdge()
        {
            if (!VisualEdgeEnabled)
            {
                return;
            }

            active = false;
            finished = true;
            step = Step.Done;
            quitFrames = 5;
        }

        public static void EndM2Suite()
        {
            if (!M2SuiteEnabled)
            {
                return;
            }

            active = false;
            finished = true;
            step = Step.Done;
            quitFrames = 5;
        }

        public static void EndM2Reload()
        {
            if (!M2ReloadEnabled)
            {
                return;
            }

            active = false;
            finished = true;
            step = Step.Done;
            quitFrames = 5;
        }

        public static void EndM3Batch1()
        {
            if (!M3Batch1Enabled)
            {
                return;
            }

            active = false;
            finished = true;
            step = Step.Done;
            quitFrames = 5;
        }

        public static void EndM3Batch1Reload()
        {
            if (!M3Batch1ReloadEnabled)
            {
                return;
            }

            active = false;
            finished = true;
            step = Step.Done;
            quitFrames = 5;
        }

        public static void EndM3Batch2()
        {
            if (!M3Batch2Enabled)
            {
                return;
            }

            active = false;
            finished = true;
            step = Step.Done;
            quitFrames = 5;
        }

        public static void EndM3Batch3()
        {
            if (!M3Batch3Enabled)
            {
                return;
            }

            active = false;
            finished = true;
            step = Step.Done;
            quitFrames = 5;
        }

        public static void EndM3Batch3Reload()
        {
            if (!M3Batch3ReloadEnabled)
            {
                return;
            }

            active = false;
            finished = true;
            step = Step.Done;
            quitFrames = 5;
        }

        public static void EndNextBatch1()
        {
            if (!NextBatch1Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndNextBatch1Reload()
        {
            if (!NextBatch1ReloadEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndNextBatch1Mig()
        {
            if (!NextBatch1MigEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndNextBatch2()
        {
            if (!NextBatch2Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndNextBatch2Reload()
        {
            if (!NextBatch2ReloadEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndNextBatch1P0()
        {
            if (!NextBatch1P0Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndNextBatch1P0Reload()
        {
            if (!NextBatch1P0ReloadEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndNextBatch3()
        {
            if (!NextBatch3Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndNextBatch3Reload()
        {
            if (!NextBatch3ReloadEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndNextBatch4()
        {
            if (!NextBatch4Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 8;
        }

        public static void EndNextBatch4Reload()
        {
            if (!NextBatch4ReloadEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 8;
        }

        public static void EndNextBatch4Reload2()
        {
            if (!NextBatch4Reload2Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 8;
        }

        public static void EndM33()
        {
            if (!M33Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndM33Reload()
        {
            if (!M33ReloadEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndB10()
        {
            if (!B10Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndB10Reload()
        {
            if (!B10ReloadEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndB11()
        {
            if (!B11Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndB11Reload()
        {
            if (!B11ReloadEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndB12()
        {
            if (!B12Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndB12Reload()
        {
            if (!B12ReloadEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndB2()
        {
            if (!B2Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndB2Reload()
        {
            if (!B2ReloadEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndB3Probe()
        {
            if (!B3ProbeEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndB3()
        {
            if (!B3Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndM31()
        {
            if (!M31Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndM31Reload()
        {
            if (!M31ReloadEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndM32()
        {
            if (!M32Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndM32Reload()
        {
            if (!M32ReloadEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndGrenade()
        {
            if (!GrenadeEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndGrenadeReload()
        {
            if (!GrenadeReloadEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndGrenadeOldSave()
        {
            if (!GrenadeOldSaveEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndFix34()
        {
            if (!Fix34AnyEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndFix34Gear()
        {
            if (!Fix34GearEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndFix34GearReload()
        {
            if (!Fix34GearReloadEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndFix34GearOldSave()
        {
            if (!Fix34GearOldSaveEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndM34Prep()
        {
            if (!M34PrepEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndM34Main()
        {
            if (!M34MainEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndM34Reload()
        {
            if (!M34ReloadEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndM34Faults()
        {
            if (!M34FaultsEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndM34FaultsReload()
        {
            if (!M34FaultsReloadEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndM380Live()
        {
            if (!M380LiveEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndM380Reload()
        {
            if (!M380ReloadEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndM380RLive()
        {
            if (!M380RLiveEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndM37EProbe()
        {
            if (!M37EProbeEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndR5Supp()
        {
            if (!R5SuppLiveEnabled && !R5SuppCold1Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndM380RReload1()
        {
            if (!M380RReload1Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndM380RReload2()
        {
            if (!M380RReload2Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndR2NeonSupp()
        {
            if (!R2NeonSuppEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndVisual36V()
        {
            if (!Visual36VEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndR3Live()
        {
            if (!R3LiveEnabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        public static void EndR3Cold1()
        {
            if (!R3Cold1Enabled) return;
            active = false; finished = true; step = Step.Done; quitFrames = 5;
        }

        private static float Level(PawnCapacityDef capacity)
        {
            return pawn.health.capacities.GetLevel(capacity);
        }

        private static string Monologue()
        {
            if (comp == null)
            {
                return "(null)";
            }

            string key = MindExpansionText.CurrentMonologueKey(comp);
            return string.IsNullOrEmpty(key) ? "(null)" : key;
        }

        private static void OnSurfaceSealed(Pawn sealedPawn)
        {
            if (sealedPawn == pawn)
            {
                sealedCount++;
            }
        }

        private static void Check(bool condition, string label)
        {
            if (!condition)
            {
                failed = true;
                Log.Error(Prefix + "FAIL " + label);
            }
        }

        private static void Fatal(string reason)
        {
            failed = true;
            Log.Error(Prefix + "FATAL " + reason);
            Finish("FAIL");
        }

        private static void Skip(string reason)
        {
            Info("SKIP " + reason);
            Finish("SKIP");
        }

        private static void Finish(string result)
        {
            if (finished)
            {
                return;
            }

            finished = true;
            active = false;
            step = Step.Done;
            if (pawn != null)
            {
                MindExpansionEvents.OnSurfaceSealed -= OnSurfaceSealed;
            }

            string line = Prefix + "RESULT=" + result;
            if (result == "FAIL")
            {
                Log.Error(line);
            }
            else
            {
                Log.Message(line);
            }

            quitFrames = 5;
        }

        private static void Info(string message)
        {
            Log.Message(Prefix + message);
        }

        private static string F(float value)
        {
            return value.ToString("0.00", CultureInfo.InvariantCulture);
        }

        private static bool Near(float actual, float expected)
        {
            return Math.Abs(actual - expected) <= Tolerance;
        }

        private static bool HasArg(string[] args, string flag)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsSandboxSavePath()
        {
            try
            {
                string path = GenFilePaths.SaveDataFolderPath;
                if (string.IsNullOrEmpty(path))
                {
                    return false;
                }

                string full = Path.GetFullPath(path).TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar);
                return string.Equals(
                    Path.GetFileName(full),
                    "SandboxSave",
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsSandboxSavePathForVisual()
        {
            return IsSandboxSavePath();
        }
    }

    public class SmokeGameComponent : GameComponent
    {
        public SmokeGameComponent(Game game)
        {
        }

        public override void StartedNewGame()
        {
            if (SmokeRunner.Enabled)
            {
                SmokeRunner.BeginNewGame();
            }
        }

        public override void LoadedGame()
        {
            if (SmokeRunner.Enabled)
            {
                SmokeRunner.LoadedGame();
            }
        }

        public override void GameComponentTick()
        {
            if (SmokeRunner.Enabled)
            {
                SmokeRunner.Tick();
            }
        }

        public override void GameComponentUpdate()
        {
            if (SmokeRunner.Enabled)
            {
                SmokeRunner.Update();
            }
        }
    }

    [HarmonyPatch(typeof(Game), "FinalizeInit")]
    internal static class Patch_SmokeGameFinalize
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            if (!SmokeRunner.Enabled)
            {
                return;
            }

            Game game = Current.Game;
            if (game == null)
            {
                return;
            }

            if (game.components == null)
            {
                game.components = new List<GameComponent>();
            }

            if (!game.components.OfType<SmokeGameComponent>().Any())
            {
                game.components.Add(new SmokeGameComponent(game));
            }
        }
    }

    [HarmonyPatch(typeof(MainMenuDrawer), "MainMenuOnGUI")]
    internal static class Patch_SmokeMainMenuAutoLoad
    {
        private static bool attempted;

        [HarmonyPostfix]
        private static void Postfix()
        {
            if (!SmokeRunner.Enabled || attempted)
            {
                return;
            }

            if (SmokeRunner.Fix34AReloadEnabled)
            {
                attempted = true;
                if (!AsfrFix34Runner.CanAutoLoad(AsfrFix34Runner.SaveA))
                {
                    Log.Error("[ASFR-Fix34] RESULT=FAIL missing " + AsfrFix34Runner.SaveA);
                    Application.Quit();
                    return;
                }

                Log.Message("[ASFR-Fix34] Auto-loading " + AsfrFix34Runner.SaveA);
                GameDataSaveLoader.LoadGame(AsfrFix34Runner.SaveA);
                return;
            }

            if (SmokeRunner.Fix34AReproEnabled)
            {
                attempted = true;
                if (!AsfrFix34Runner.CanAutoLoad(AsfrFix34Runner.SaveARepro))
                {
                    Log.Error("[ASFR-Fix34] RESULT=FAIL missing " + AsfrFix34Runner.SaveARepro);
                    Application.Quit();
                    return;
                }

                Log.Message("[ASFR-Fix34] Auto-loading " + AsfrFix34Runner.SaveARepro);
                GameDataSaveLoader.LoadGame(AsfrFix34Runner.SaveARepro);
                return;
            }

            if (SmokeRunner.Fix34AReproReloadEnabled)
            {
                attempted = true;
                if (!AsfrFix34Runner.CanAutoLoad(AsfrFix34Runner.SaveAReproAfter))
                {
                    Log.Error("[ASFR-Fix34] RESULT=FAIL missing " + AsfrFix34Runner.SaveAReproAfter);
                    Application.Quit();
                    return;
                }

                Log.Message("[ASFR-Fix34] Auto-loading " + AsfrFix34Runner.SaveAReproAfter);
                GameDataSaveLoader.LoadGame(AsfrFix34Runner.SaveAReproAfter);
                return;
            }

            if (SmokeRunner.Fix34BReproEnabled)
            {
                attempted = true;
                if (!AsfrFix34Runner.CanAutoLoad(AsfrFix34Runner.SaveBRepro))
                {
                    Log.Error("[ASFR-Fix34] RESULT=FAIL missing " + AsfrFix34Runner.SaveBRepro);
                    Application.Quit();
                    return;
                }

                Log.Message("[ASFR-Fix34] Auto-loading " + AsfrFix34Runner.SaveBRepro);
                GameDataSaveLoader.LoadGame(AsfrFix34Runner.SaveBRepro);
                return;
            }

            if (SmokeRunner.M33ReloadEnabled)
            {
                attempted = true;
                if (!AsfrM33TraceRunner.CanAutoLoadReloadSave())
                {
                    Log.Error("[ASFR-M33Reload] RESULT=FAIL automatic load requires ME_ASFR_M33.marker and ME_ASFR_M33.rws");
                    Application.Quit();
                    return;
                }

                Log.Message("[ASFR-M33Reload] Auto-loading " + AsfrM33TraceRunner.SavePath);
                GameDataSaveLoader.LoadGame(AsfrM33TraceRunner.SaveName);
                return;
            }

            if (SmokeRunner.B10ReloadEnabled)
            {
                attempted = true;
                if (!AsfrB10Runner.CanAutoLoadReloadSave())
                {
                    Log.Error("[ASFR-B10Reload] RESULT=FAIL automatic load requires M33_B10.marker and M33_B10.rws");
                    Application.Quit();
                    return;
                }

                Log.Message("[ASFR-B10Reload] Auto-loading " + AsfrB10Runner.SavePath);
                GameDataSaveLoader.LoadGame(AsfrB10Runner.SaveName);
                return;
            }

            if (SmokeRunner.B11ReloadEnabled)
            {
                attempted = true;
                if (!AsfrB11Runner.CanAutoLoadReloadSave())
                {
                    Log.Error("[ASFR-B11Reload] RESULT=FAIL automatic load requires M33_B11.marker and M33_B11.rws");
                    Application.Quit();
                    return;
                }

                Log.Message("[ASFR-B11Reload] Auto-loading " + AsfrB11Runner.SavePath);
                GameDataSaveLoader.LoadGame(AsfrB11Runner.SaveName);
                return;
            }

            if (SmokeRunner.B12ReloadEnabled)
            {
                attempted = true;
                if (!AsfrB12Runner.CanAutoLoadReloadSave())
                {
                    Log.Error("[ASFR-B12Reload] RESULT=FAIL automatic load requires M33_B12.marker and M33_B12.rws");
                    Application.Quit();
                    return;
                }

                Log.Message("[ASFR-B12Reload] Auto-loading " + AsfrB12Runner.SavePath);
                GameDataSaveLoader.LoadGame(AsfrB12Runner.SaveName);
                return;
            }

            if (SmokeRunner.B2ReloadEnabled)
            {
                attempted = true;
                if (!AsfrB2Runner.CanAutoLoadReloadSave())
                {
                    Log.Error("[ASFR-B2Reload] RESULT=FAIL automatic load requires M33_B2.marker and M33_B2.rws");
                    Application.Quit();
                    return;
                }

                Log.Message("[ASFR-B2Reload] Auto-loading " + AsfrB2Runner.SavePath);
                GameDataSaveLoader.LoadGame(AsfrB2Runner.SaveName);
                return;
            }

            if (SmokeRunner.M3Batch1ReloadEnabled)
            {
                attempted = true;
                if (!AsfrM3Batch1Runner.CanAutoLoadReloadSave())
                {
                    Log.Error("[ASFR-M3B1Reload] RESULT=FAIL automatic load requires ME_M3_B1.marker and ME_M3_B1.rws");
                    Application.Quit();
                    return;
                }

                AsfrM3Batch1Runner.InfoReload("Auto-loading " + AsfrM3Batch1Runner.SavePath);
                GameDataSaveLoader.LoadGame(AsfrM3Batch1Runner.SaveName);
                return;
            }

            if (SmokeRunner.M3Batch3ReloadEnabled)
            {
                attempted = true;
                if (!AsfrM3Batch3Runner.CanAutoLoadReloadSave())
                {
                    Log.Error("[ASFR-M3B3Reload] RESULT=FAIL automatic load requires ME_M3_B3.marker and ME_M3_B3.rws");
                    Application.Quit();
                    return;
                }

                AsfrM3Batch3Runner.InfoReload("Auto-loading " + AsfrM3Batch3Runner.SavePath);
                GameDataSaveLoader.LoadGame(AsfrM3Batch3Runner.SaveName);
                return;
            }

            if (SmokeRunner.NextBatch1ReloadEnabled)
            {
                attempted = true;
                if (!AsfrNextBatch1Runner.CanAutoLoadReloadSave())
                {
                    Log.Error("[ASFR-NextB1Reload] RESULT=FAIL automatic load requires ME_Next_B1.marker and ME_Next_B1.rws");
                    Application.Quit();
                    return;
                }

                AsfrNextBatch1Runner.InfoReload("Auto-loading " + AsfrNextBatch1Runner.SavePath);
                GameDataSaveLoader.LoadGame(AsfrNextBatch1Runner.SaveName);
                return;
            }

            if (SmokeRunner.NextBatch1MigEnabled)
            {
                attempted = true;
                if (!AsfrNextBatch1Runner.CanAutoLoadMigSave())
                {
                    Log.Error("[ASFR-NextB1Mig] RESULT=FAIL automatic load requires ME_Next_Mig.marker and ME_Next_Mig.rws");
                    Application.Quit();
                    return;
                }

                AsfrNextBatch1Runner.InfoMig("Auto-loading " + AsfrNextBatch1Runner.MigSavePath);
                GameDataSaveLoader.LoadGame(AsfrNextBatch1Runner.MigSaveName);
                return;
            }

            if (SmokeRunner.NextBatch2ReloadEnabled)
            {
                attempted = true;
                if (!AsfrNextBatch2Runner.CanAutoLoadReloadSave())
                {
                    Log.Error("[ASFR-NextB2Reload] RESULT=FAIL automatic load requires ME_Next_B2.marker and ME_Next_B2.rws");
                    Application.Quit();
                    return;
                }

                AsfrNextBatch2Runner.InfoReload("Auto-loading " + AsfrNextBatch2Runner.SavePath);
                GameDataSaveLoader.LoadGame(AsfrNextBatch2Runner.SaveName);
                return;
            }

            if (SmokeRunner.NextBatch1P0ReloadEnabled)
            {
                attempted = true;
                if (!AsfrNextBatch1P0Runner.CanAutoLoadReloadSave())
                {
                    Log.Error("[ASFR-NextB1P0Reload] RESULT=FAIL automatic load requires ME_Next_B1P0.marker and ME_Next_B1P0.rws");
                    Application.Quit();
                    return;
                }

                AsfrNextBatch1P0Runner.InfoReload("Auto-loading " + AsfrNextBatch1P0Runner.SavePath);
                GameDataSaveLoader.LoadGame(AsfrNextBatch1P0Runner.SaveName);
                return;
            }

            if (SmokeRunner.NextBatch3ReloadEnabled)
            {
                attempted = true;
                if (!AsfrNextBatch3Runner.CanAutoLoadReloadSave())
                {
                    Log.Error("[ASFR-NextB3Reload] RESULT=FAIL automatic load requires ME_Next_B3.marker and ME_Next_B3.rws");
                    Application.Quit();
                    return;
                }

                AsfrNextBatch3Runner.InfoReload("Auto-loading " + AsfrNextBatch3Runner.SavePath);
                GameDataSaveLoader.LoadGame(AsfrNextBatch3Runner.SaveName);
                return;
            }

            if (SmokeRunner.NextBatch4ReloadEnabled)
            {
                attempted = true;
                if (!AsfrNextBatch4Runner.CanAutoLoadReloadSave())
                {
                    Log.Error("[ASFR-NextB4Reload] RESULT=FAIL automatic load requires ME_Next_B4.marker and ME_Next_B4.rws");
                    Application.Quit();
                    return;
                }

                AsfrNextBatch4Runner.InfoReload("Auto-loading " + AsfrNextBatch4Runner.SavePath);
                GameDataSaveLoader.LoadGame(AsfrNextBatch4Runner.SaveName);
                return;
            }

            if (SmokeRunner.NextBatch4Reload2Enabled)
            {
                attempted = true;
                if (!AsfrNextBatch4Runner.CanAutoLoadReload2Save())
                {
                    Log.Error("[ASFR-NextB4Reload2] RESULT=FAIL automatic load requires ME_Next_B4_R2.marker and ME_Next_B4_R2.rws");
                    Application.Quit();
                    return;
                }

                AsfrNextBatch4Runner.InfoReload2("Auto-loading " + AsfrNextBatch4Runner.Save2Path);
                GameDataSaveLoader.LoadGame(AsfrNextBatch4Runner.Save2Name);
                return;
            }

            if (SmokeRunner.M31ReloadEnabled)
            {
                attempted = true;
                if (!AsfrM31Runner.CanAutoLoadReloadSave())
                {
                    Log.Error("[ASFR-M31Reload] RESULT=FAIL automatic load requires ME_ASFR_M31.marker and ME_ASFR_M31.rws");
                    Application.Quit();
                    return;
                }

                AsfrM31Runner.InfoReload("Auto-loading " + AsfrM31Runner.SavePath);
                GameDataSaveLoader.LoadGame(AsfrM31Runner.SaveName);
                return;
            }

            if (SmokeRunner.M32ReloadEnabled)
            {
                attempted = true;
                if (!AsfrM32StatueRunner.CanAutoLoadReloadSave())
                {
                    Log.Error("[ASFR-M32Reload] RESULT=FAIL automatic load requires ME_ASFR_M32.marker and ME_ASFR_M32.rws");
                    Application.Quit();
                    return;
                }

                AsfrM32StatueRunner.InfoReload("Auto-loading " + AsfrM32StatueRunner.SavePath);
                GameDataSaveLoader.LoadGame(AsfrM32StatueRunner.SaveName);
                return;
            }

            if (SmokeRunner.GrenadeReloadEnabled)
            {
                attempted = true;
                if (!AsfrGrenadeRunner.CanAutoLoadReloadSave())
                {
                    Log.Error("[ASFR-GrenadeReload] RESULT=FAIL automatic load requires ME_ASFR_Grenade.marker and ME_ASFR_Grenade.rws");
                    Application.Quit();
                    return;
                }

                Log.Message("[ASFR-GrenadeReload] Auto-loading " + AsfrGrenadeRunner.SavePath);
                GameDataSaveLoader.LoadGame(AsfrGrenadeRunner.SaveName);
                return;
            }

            if (SmokeRunner.GrenadeOldSaveEnabled)
            {
                attempted = true;
                if (!AsfrGrenadeRunner.CanAutoLoadOldSave())
                {
                    Log.Error("[ASFR-GrenadeOld] RESULT=FAIL automatic load requires sandbox save ME_ASFR_Grenade_Old.rws");
                    Application.Quit();
                    return;
                }

                Log.Message("[ASFR-GrenadeOld] Auto-loading " + AsfrGrenadeRunner.OldSavePath);
                GameDataSaveLoader.LoadGame(AsfrGrenadeRunner.OldSaveName);
                return;
            }

            if (SmokeRunner.Fix34GearReloadEnabled)
            {
                attempted = true;
                if (!AsfrFix34GearRunner.CanAutoLoadReloadSave())
                {
                    Log.Error("[ASFR-Fix34GearReload] RESULT=FAIL automatic load requires ME_Fix34_Gear.marker and ME_Fix34_Gear.rws");
                    Application.Quit();
                    return;
                }

                Log.Message("[ASFR-Fix34GearReload] Auto-loading " + AsfrFix34GearRunner.SavePath);
                GameDataSaveLoader.LoadGame(AsfrFix34GearRunner.SaveName);
                return;
            }

            if (SmokeRunner.Fix34GearOldSaveEnabled)
            {
                attempted = true;
                if (!AsfrFix34GearRunner.CanAutoLoadOldSave())
                {
                    Log.Error("[ASFR-Fix34GearOld] RESULT=FAIL automatic load requires sandbox save ME_Fix34_Gear_Old.rws");
                    Application.Quit();
                    return;
                }

                Log.Message("[ASFR-Fix34GearOld] Auto-loading " + AsfrFix34GearRunner.OldSavePath);
                GameDataSaveLoader.LoadGame(AsfrFix34GearRunner.OldSaveName);
                return;
            }

            if (SmokeRunner.M34ReloadEnabled)
            {
                attempted = true;
                if (!AsfrM34ReclamationRunner.CanAutoLoad(AsfrM34ReclamationRunner.SaveMain))
                {
                    Log.Error("[ASFR-M34] RESULT=FAIL missing " + AsfrM34ReclamationRunner.SaveMain);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-M34] Auto-loading " + AsfrM34ReclamationRunner.SaveMain);
                GameDataSaveLoader.LoadGame(AsfrM34ReclamationRunner.SaveMain);
                return;
            }

            if (SmokeRunner.M34FaultsReloadEnabled)
            {
                attempted = true;
                if (!AsfrM34ReclamationRunner.CanAutoLoad(AsfrM34ReclamationRunner.SaveFaults))
                {
                    Log.Error("[ASFR-M34] RESULT=FAIL missing " + AsfrM34ReclamationRunner.SaveFaults);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-M34] Auto-loading " + AsfrM34ReclamationRunner.SaveFaults);
                GameDataSaveLoader.LoadGame(AsfrM34ReclamationRunner.SaveFaults);
                return;
            }

            if (SmokeRunner.M380ReloadEnabled)
            {
                attempted = true;
                if (!AsfrM380And36ERunner.CanAutoLoad())
                {
                    Log.Error("[ASFR-M380-36E] RESULT=FAIL missing " + AsfrM380And36ERunner.SavePostTheft);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-M380-36E] Auto-loading " + AsfrM380And36ERunner.SavePostTheft);
                GameDataSaveLoader.LoadGame(AsfrM380And36ERunner.SavePostTheft);
                return;
            }

            if (SmokeRunner.M380RReload1Enabled)
            {
                attempted = true;
                if (!AsfrM380RRunner.CanAutoLoadStolen())
                {
                    Log.Error("[ASFR-M380R] RESULT=FAIL missing " + AsfrM380RRunner.SaveStolen);
                    Application.Quit();
                    return;
                }

                Log.Message("[ASFR-M380R] Auto-loading " + AsfrM380RRunner.SaveStolen);
                GameDataSaveLoader.LoadGame(AsfrM380RRunner.SaveStolen);
                return;
            }

            if (SmokeRunner.M380RReload2Enabled)
            {
                attempted = true;
                if (!AsfrM380RRunner.CanAutoLoadReturned())
                {
                    Log.Error("[ASFR-M380R] RESULT=FAIL missing " + AsfrM380RRunner.SaveReturned);
                    Application.Quit();
                    return;
                }

                Log.Message("[ASFR-M380R] Auto-loading " + AsfrM380RRunner.SaveReturned);
                GameDataSaveLoader.LoadGame(AsfrM380RRunner.SaveReturned);
                return;
            }

            if (SmokeRunner.R3Cold1Enabled)
            {
                attempted = true;
                string savePath = GenFilePaths.FilePathForSavedGame("ME_R3_Integrated");
                if (!File.Exists(savePath))
                {
                    Log.Error("[ASFR-R3] RESULT=FAIL missing ME_R3_Integrated");
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-R3] Auto-loading ME_R3_Integrated");
                GameDataSaveLoader.LoadGame("ME_R3_Integrated");
                return;
            }

            if (SmokeRunner.R4IntCold1Enabled)
            {
                attempted = true;
                string savePath = GenFilePaths.FilePathForSavedGame(AsfrR4IntegratedRunner.SaveCold1);
                if (!File.Exists(savePath))
                {
                    Log.Error("[ASFR-R4-INT] RESULT=FAIL missing " + AsfrR4IntegratedRunner.SaveCold1);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-R4-INT] Auto-loading " + AsfrR4IntegratedRunner.SaveCold1);
                GameDataSaveLoader.LoadGame(AsfrR4IntegratedRunner.SaveCold1);
                return;
            }

            if (SmokeRunner.R4IntCold2Enabled)
            {
                attempted = true;
                string savePath = GenFilePaths.FilePathForSavedGame(AsfrR4IntegratedRunner.SaveCold2);
                if (!File.Exists(savePath))
                {
                    Log.Error("[ASFR-R4-INT] RESULT=FAIL missing " + AsfrR4IntegratedRunner.SaveCold2);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-R4-INT] Auto-loading " + AsfrR4IntegratedRunner.SaveCold2);
                GameDataSaveLoader.LoadGame(AsfrR4IntegratedRunner.SaveCold2);
                return;
            }

            if (SmokeRunner.R5SuppCold1Enabled)
            {
                attempted = true;
                if (!AsfrR5SuppRunner.CanAutoLoadCold1())
                {
                    Log.Error("[ASFR-R5-SUPP] RESULT=FAIL missing " + AsfrR5SuppRunner.SaveCold1);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-R5-SUPP] Auto-loading " + AsfrR5SuppRunner.SaveCold1);
                GameDataSaveLoader.LoadGame(AsfrR5SuppRunner.SaveCold1);
                return;
            }

            if (SmokeRunner.R6RingCold1Enabled)
            {
                attempted = true;
                if (!AsfrR6RingRunner.CanAutoLoadCold1())
                {
                    Log.Error("[ASFR-R6-RING] RESULT=FAIL missing " + AsfrR6RingRunner.SaveCold1);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-R6-RING] Auto-loading " + AsfrR6RingRunner.SaveCold1);
                GameDataSaveLoader.LoadGame(AsfrR6RingRunner.SaveCold1);
                return;
            }

            if (SmokeRunner.R6RingCold2Enabled)
            {
                attempted = true;
                if (!AsfrR6RingRunner.CanAutoLoadCold2())
                {
                    Log.Error("[ASFR-R6-RING] RESULT=FAIL missing " + AsfrR6RingRunner.SaveCold2);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-R6-RING] Auto-loading " + AsfrR6RingRunner.SaveCold2);
                GameDataSaveLoader.LoadGame(AsfrR6RingRunner.SaveCold2);
                return;
            }

            if (SmokeRunner.R7Cold1Enabled)
            {
                attempted = true;
                if (!AsfrR7IntegratedRunner.CanAutoLoadCold1())
                {
                    Log.Error("[ASFR-R7] RESULT=FAIL missing " + AsfrR7IntegratedRunner.SaveCold1);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-R7] Auto-loading " + AsfrR7IntegratedRunner.SaveCold1);
                GameDataSaveLoader.LoadGame(AsfrR7IntegratedRunner.SaveCold1);
                return;
            }

            if (SmokeRunner.R7Cold2Enabled)
            {
                attempted = true;
                if (!AsfrR7IntegratedRunner.CanAutoLoadCold2())
                {
                    Log.Error("[ASFR-R7] RESULT=FAIL missing " + AsfrR7IntegratedRunner.SaveCold2);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-R7] Auto-loading " + AsfrR7IntegratedRunner.SaveCold2);
                GameDataSaveLoader.LoadGame(AsfrR7IntegratedRunner.SaveCold2);
                return;
            }

            if (SmokeRunner.R8Cold1Enabled)
            {
                attempted = true;
                if (!AsfrR8IntegratedRunner.CanAutoLoadCold1())
                {
                    Log.Error("[ASFR-R8] RESULT=FAIL missing " + AsfrR8IntegratedRunner.SaveCold1);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-R8] Auto-loading " + AsfrR8IntegratedRunner.SaveCold1);
                GameDataSaveLoader.LoadGame(AsfrR8IntegratedRunner.SaveCold1);
                return;
            }

            if (SmokeRunner.R8Cold2Enabled)
            {
                attempted = true;
                if (!AsfrR8IntegratedRunner.CanAutoLoadCold2())
                {
                    Log.Error("[ASFR-R8] RESULT=FAIL missing " + AsfrR8IntegratedRunner.SaveCold2);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-R8] Auto-loading " + AsfrR8IntegratedRunner.SaveCold2);
                GameDataSaveLoader.LoadGame(AsfrR8IntegratedRunner.SaveCold2);
                return;
            }

            if (SmokeRunner.R9SosColdAEnabled)
            {
                attempted = true;
                if (!AsfrR9SosRunner.CanAutoLoadColdA())
                {
                    Log.Error("[ASFR-R9-SOS] RESULT=FAIL missing " + AsfrR9SosRunner.SaveColdA);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-R9-SOS] Auto-loading " + AsfrR9SosRunner.SaveColdA);
                GameDataSaveLoader.LoadGame(AsfrR9SosRunner.SaveColdA);
                return;
            }

            if (SmokeRunner.R9SosColdBEnabled)
            {
                attempted = true;
                if (!AsfrR9SosRunner.CanAutoLoadColdB())
                {
                    Log.Error("[ASFR-R9-SOS] RESULT=FAIL missing " + AsfrR9SosRunner.SaveColdB);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-R9-SOS] Auto-loading " + AsfrR9SosRunner.SaveColdB);
                GameDataSaveLoader.LoadGame(AsfrR9SosRunner.SaveColdB);
                return;
            }

            if (SmokeRunner.Alpha2ReloadEnabled)
            {
                attempted = true;
                if (!AsfrAlpha2Runner.CanAutoLoadReload())
                {
                    Log.Error("[ASFR-Alpha2Reload] RESULT=FAIL missing " + AsfrAlpha2Runner.SaveName);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-Alpha2Reload] Auto-loading " + AsfrAlpha2Runner.SaveName);
                GameDataSaveLoader.LoadGame(AsfrAlpha2Runner.SaveName);
                return;
            }

            if (SmokeRunner.Alpha2LegacyReloadEnabled)
            {
                attempted = true;
                if (!AsfrAlpha2Runner.CanAutoLoadLegacy())
                {
                    Log.Error("[ASFR-Alpha2Legacy] RESULT=FAIL missing " + AsfrAlpha2Runner.LegacySaveName);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-Alpha2Legacy] Auto-loading " + AsfrAlpha2Runner.LegacySaveName);
                GameDataSaveLoader.LoadGame(AsfrAlpha2Runner.LegacySaveName);
                return;
            }

            if (SmokeRunner.Alpha3ReloadEnabled)
            {
                attempted = true;
                if (!AsfrAlpha3Runner.CanAutoLoadReload())
                {
                    Log.Error("[ASFR-Alpha3Reload] RESULT=FAIL missing " + AsfrAlpha3Runner.SaveName);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-Alpha3Reload] Auto-loading " + AsfrAlpha3Runner.SaveName);
                GameDataSaveLoader.LoadGame(AsfrAlpha3Runner.SaveName);
                return;
            }

            if (SmokeRunner.Alpha3LegacyReloadEnabled)
            {
                attempted = true;
                if (!AsfrAlpha3Runner.CanAutoLoadLegacy())
                {
                    Log.Error("[ASFR-Alpha3Legacy] RESULT=FAIL missing " + AsfrAlpha3Runner.LegacySaveName);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-Alpha3Legacy] Auto-loading " + AsfrAlpha3Runner.LegacySaveName);
                GameDataSaveLoader.LoadGame(AsfrAlpha3Runner.LegacySaveName);
                return;
            }

            if (SmokeRunner.Fix2ReloadEnabled)
            {
                attempted = true;
                if (!AsfrFix2Runner.CanAutoLoadReload())
                {
                    Log.Error("[ASFR-Fix2Reload] RESULT=FAIL missing " + AsfrFix2Runner.SaveName);
                    Application.Quit();
                    return;
                }
                Log.Message("[ASFR-Fix2Reload] Auto-loading " + AsfrFix2Runner.SaveName);
                GameDataSaveLoader.LoadGame(AsfrFix2Runner.SaveName);
                return;
            }

            if (!SmokeRunner.M2ReloadEnabled)
            {
                return;
            }

            attempted = true;
            if (!SmokeRunner.IsSandboxSavePathForVisual())
            {
                Log.Error("[ASFR-M2Reload] RESULT=FAIL automatic load blocked by sandbox guard");
                Application.Quit();
                return;
            }

            if (!AsfrM2SuiteRunner.CanAutoLoadReloadSave())
            {
                Log.Error("[ASFR-M2Reload] RESULT=FAIL automatic load requires marker ME_M2_Suite.marker and ME_M2_Suite.rws");
                Application.Quit();
                return;
            }

            AsfrM2SuiteRunner.InfoReload("Auto-loading " + AsfrM2SuiteRunner.SavePath);
            try
            {
                GameDataSaveLoader.LoadGame(AsfrM2SuiteRunner.SaveName);
            }
            catch (Exception ex)
            {
                Log.Error("[ASFR-M2Reload] RESULT=FAIL automatic load threw "
                    + ex.GetType().Name + ": " + ex.Message);
                Application.Quit();
            }
        }
    }
}
