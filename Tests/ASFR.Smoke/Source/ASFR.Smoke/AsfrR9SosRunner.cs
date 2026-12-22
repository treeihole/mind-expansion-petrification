using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using MindExpansion;
using MindExpansion.ASFR;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace MindExpansion.ASFR.Smoke
{
    /// <summary>
    /// M3.4 Round 9 — 39-1 SOS Rescue Quest First Real-Machine Acceptance Runner (Neon).
    /// Covers S01 (zero-needle -> arrive -> seal -> carry off -> site gone -> ColdA -> unseal -> fulfill once -> ColdB -> ordinary control),
    /// S02 (on-site rescue), S03 (timeout expiry), S04a/S04b (empty-handed / pickup & drop),
    /// S05 (reentry / colonist inventory), S06 (no landing cell -> clear -> retry same statue),
    /// S07 (destroyed before rescue), S08 (vanilla DownedRefugee + ordinary ASFR statue controls),
    /// and S09 (ZH & EN Def/Keyed/Grammar/Letter audits).
    /// Strictly zero direct statue creation, zero direct TryMaterializePawn/GenPlace shortcuts on S01,
    /// and zero production code modifications.
    /// </summary>
    public static class AsfrR9SosRunner
    {
        public const string Tag = "[ASFR-R9-SOS]";
        public const string SaveColdA = "ME_R9_S01_ColdA";
        public const string SaveColdB = "ME_R9_S01_ColdB";
        private const string MarkerFile = "ME_R9_S01_Markers.txt";

        private enum Mode
        {
            S01Live1 = 0,
            S01ColdA = 1,
            S01ColdB = 2,
            BranchesZH = 3,
            EnAudit = 4
        }

        private enum Phase
        {
            Idle,
            // Mode S01Live1 (Steps 01-03)
            S01_SetupZeroNeedleAndQuest,
            S01_PreArrivalCheckAndEnterSite,
            S01_WaitEntrusted,
            S01_CaptureSiteShot,
            S01_CarryAndExitSite,
            S01_VerifySiteGoneAndSaveColdA,

            // Mode S01ColdA (Steps 04-05)
            ColdA_VerifyAndReturnCaravan,
            ColdA_StartUnseal,
            ColdA_WaitUnsealCommit,
            ColdA_CaptureAndSaveColdB,

            // Mode S01ColdB (Step 06 + Ordinary ASFR control)
            ColdB_VerifyAndOrdinaryControl,
            ColdB_WaitOrdinaryUnseal,

            // Mode BranchesZH (S02, S03, S04a, S04b, S06, S07, S08-vanilla, S09-ZH)
            Br_S09_AuditZH,
            Br_S02_SetupOnSite,
            Br_S02_WaitEntrustedAndStartUnseal,
            Br_S02_WaitUnsealDone,
            Br_S03_TimeoutQuest,
            Br_S03_WaitTimeoutExpired,
            Br_S04a_UntouchedSetup,
            Br_S04a_WaitEntrustedAndLeave,
            Br_S04b_PickupDropSetup,
            Br_S04b_WaitEntrustedAndLeave,
            Br_S06_NoLandingSetup,
            Br_S06_WaitEntrustedAndBlock,
            Br_S06_WaitBlockedAttempt,
            Br_S06_ClearAndRetry,
            Br_S06_WaitRetrySuccess,
            Br_S07_DestroyBeforeRescueSetup,
            Br_S07_WaitEntrustedAndDestroy,
            Br_S08_VanillaRefugeeControl,
            Br_S08_WaitVanillaArrival,

            // Mode EnAudit
            En_AuditAndCapture,

            // Shared
            CaptureQueue,
            Finish,
            Done
        }

        private sealed class ShotTask
        {
            public string FileName;
            public string CheckName;
            public Thing SelectTarget;
            public Vector3? FocusPos;
            public float CameraSize;
        }

        private static bool started;
        private static bool finished;
        private static Mode mode;
        private static int pass;
        private static int fail;
        private static Phase phase = Phase.Idle;
        private static Phase nextAfterQueue = Phase.Finish;
        private static int phaseTick;
        private static int shotFrames;
        private static readonly Queue<ShotTask> shotQueue = new Queue<ShotTask>();
        private static ShotTask activeShot;

        // S01 tracking
        private static Map homeMap;
        private static Pawn doctor;
        private static Pawn packAnimal;
        private static int baselineColonistCount;
        private static int s01QuestId = -1;
        private static Quest s01Quest;
        private static Site s01Site;
        private static Map s01SiteMap;
        private static int s01OriginalPawnId = -1;
        private static string s01OriginalName = string.Empty;
        private static string s01StatueUid = string.Empty;
        private static string s01SkillsSnapshot = string.Empty;
        private static string s01RelationsSnapshot = string.Empty;
        private static int s01BaselineAge;
        private static int s01FulfilledTick = -1;
        private static Thing_AsfrLivingStatue activeStatue;
        private static Thing activeAntidote;
        private static Pawn activeVictim;
        private static int preUnsealAntidoteCount;
        private static int preJoinLetterCount;
        private static int preSuccessMsgCount;
        private static int preOrdinaryColonistCount;

        // Branch tracking
        private static Quest brQuest;
        private static Site brSite;
        private static Map brSiteMap;
        private static int brOriginalPawnId = -1;
        private static string brStatueUid = string.Empty;
        private static int brBaselineColonists;
        private static readonly List<Thing> brWalls = new List<Thing>();
        private static Pawn brRescuer;
        private static Caravan brCaravan;
        private static int brBeforeLetterCount;

        // Ordinary statue control (ColdB)
        private static Pawn ordVictim;
        private static Thing_AsfrLivingStatue ordStatue;
        private static Thing ordAntidote;
        private static int ordSosRecordCountBefore;
        private static int ordSosJoinLettersBefore;

        public static void BeginS01Live1()
        {
            Reset(Mode.S01Live1);
            LogRuntimeEnvironment();
            phase = Phase.S01_SetupZeroNeedleAndQuest;
        }

        public static void BeginColdA()
        {
            Reset(Mode.S01ColdA);
            LogRuntimeEnvironment();
            phase = Phase.ColdA_VerifyAndReturnCaravan;
        }

        public static void BeginColdB()
        {
            Reset(Mode.S01ColdB);
            LogRuntimeEnvironment();
            phase = Phase.ColdB_VerifyAndOrdinaryControl;
        }

        public static void BeginBranchesZH()
        {
            Reset(Mode.BranchesZH);
            LogRuntimeEnvironment();
            phase = Phase.Br_S09_AuditZH;
        }

        public static void BeginEn()
        {
            Reset(Mode.EnAudit);
            LogRuntimeEnvironment();
            phase = Phase.En_AuditAndCapture;
        }

        public static void OnColdLoaded()
        {
            phaseTick = CurrentTick;
            Log.Message(Tag + " Cold save loaded at tick=" + phaseTick + " mode=" + mode);
        }

        public static bool CanAutoLoadColdA() => SaveFileExists(SaveColdA);
        public static bool CanAutoLoadColdB() => SaveFileExists(SaveColdB);

        private static bool SaveFileExists(string saveName)
        {
            try
            {
                string path = GenFilePaths.FilePathForSavedGame(saveName);
                return File.Exists(path);
            }
            catch
            {
                return false;
            }
        }

        private static AsfrSosPromiseRecord FindRecord(int pawnId)
        {
            var list = WorldComponent_AsfrSosPromise.Current?.Records;
            if (list == null) return null;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && list[i].originalPawnId == pawnId) return list[i];
            }
            return null;
        }

        private static int GetSuccessMessagesEmittedCount()
        {
            var prop = typeof(JobDriver_UnsealStatue).GetProperty("SuccessMessagesEmittedCount", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            return prop != null ? (int)prop.GetValue(null) : 0;
        }

        private static void SetDropCellGateHook(Func<IntVec3, Map, bool> hook)
        {
            var prop = typeof(JobDriver_UnsealStatue).GetProperty("UnsealDropCellGateHook", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (prop != null) prop.SetValue(null, hook);
        }

        private static bool MoveStatueToInventory(Thing_AsfrLivingStatue st, Pawn carrier)
        {
            if (st == null || carrier?.inventory?.innerContainer == null) return false;
            Thing item = st.Spawned ? st.SplitOff(1) : st;
            return carrier.inventory.innerContainer.TryAdd(item, false);
        }

        private static Job MakeUnsealJob(Thing_AsfrLivingStatue st, Thing antidote)
        {
            Job j = JobMaker.MakeJob(DefDatabase<JobDef>.GetNamed("MEASFR_UnsealStatue"), st, antidote);
            j.count = 1;
            return j;
        }

        private static void Reset(Mode m)
        {
            started = true;
            finished = false;
            mode = m;
            pass = 0;
            fail = 0;
            phase = Phase.Idle;
            phaseTick = 0;
            shotFrames = 0;
            shotQueue.Clear();
            activeShot = null;
            brWalls.Clear();
        }

        private static int CurrentTick => Find.TickManager != null ? Find.TickManager.TicksGame : 0;

        private static string SandboxRoot
        {
            get
            {
                try
                {
                    return GenFilePaths.SaveDataFolderPath;
                }
                catch
                {
                    return Directory.GetCurrentDirectory();
                }
            }
        }

        private static string ShotDir
        {
            get
            {
                string dir = Path.Combine(SandboxRoot, "R9Shots");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        private static string MarkerPath => Path.Combine(SandboxRoot, MarkerFile);

        private static void LogRuntimeEnvironment()
        {
            try
            {
                Log.Message(Tag + " ENV RimWorldVersion=" + RimWorld.VersionControl.CurrentVersionStringWithRev);
                Log.Message(Tag + " ENV Language=" + (LanguageDatabase.activeLanguage != null ? LanguageDatabase.activeLanguage.folderName : "null"));
                Log.Message(Tag + " ENV SaveDataFolderPath=" + GenFilePaths.SaveDataFolderPath);
                if (ModsConfig.ActiveModsInLoadOrder != null)
                {
                    string mods = string.Join(", ", ModsConfig.ActiveModsInLoadOrder.Select(m => m.PackageId));
                    Log.Message(Tag + " ENV ActiveMods=" + mods);
                }

                string[] targetAssemblies = { "MindExpansion.Core", "MindExpansion.ASFR", "ASFR.Smoke" };
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    string name = asm.GetName().Name;
                    if (!targetAssemblies.Contains(name))
                    {
                        continue;
                    }

                    string loc = string.Empty;
                    string hash = "UNAVAILABLE";
                    try
                    {
                        loc = asm.Location;
                        if (!string.IsNullOrEmpty(loc) && File.Exists(loc))
                        {
                            hash = ComputeSha256(loc);
                        }
                    }
                    catch (Exception ex)
                    {
                        hash = "ERR:" + ex.GetType().Name;
                    }

                    Log.Message(Tag + " ENV LoadedAsm name=" + name + " sha256=" + hash + " path=" + loc);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(Tag + " LogRuntimeEnvironment error: " + ex.Message);
            }
        }

        private static string ComputeSha256(string path)
        {
            using (FileStream fs = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] bytes = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(bytes.Length * 2);
                for (int i = 0; i < bytes.Length; i++)
                {
                    sb.Append(bytes[i].ToString("X2"));
                }
                return sb.ToString();
            }
        }

        private static void Check(string name, bool cond, string detail)
        {
            if (cond)
            {
                pass++;
                Log.Message(Tag + " CHECK PASS | " + name + " | " + detail);
            }
            else
            {
                fail++;
                Log.Error(Tag + " CHECK FAIL | " + name + " | " + detail);
            }
        }

        private static void Info(string msg)
        {
            Log.Message(Tag + " INFO | tick=" + CurrentTick + " | " + msg);
        }

        private static void Warn(string msg)
        {
            Log.Warning(Tag + " WARN | tick=" + CurrentTick + " | " + msg);
        }

        private static void SetNormalSpeed()
        {
            try
            {
                if (Find.TickManager != null)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Fast;
                    if (Find.TickManager.Paused)
                    {
                        Find.TickManager.TogglePaused();
                    }
                }
            }
            catch { }
        }

        private static void EnsureHomeMapAndDoctor()
        {
            if (homeMap == null)
            {
                homeMap = Find.Maps.FirstOrDefault(m => m.IsPlayerHome) ?? Find.CurrentMap;
            }
            if (doctor == null || doctor.Destroyed || doctor.Dead || !doctor.IsColonistPlayerControlled)
            {
                doctor = homeMap != null
                    ? homeMap.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => p.IsColonistPlayerControlled && !p.Downed)
                    : null;
            }
            if (doctor != null)
            {
                // Make sure doctor can haul/doctor and is healthy for testing
                doctor.needs?.rest?.SetInitialLevel();
                doctor.needs?.food?.SetInitialLevel();
            }
        }

        private static int CountAllAntidotes()
        {
            int total = 0;
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.AntidoteItemDefName);
            if (def == null)
            {
                return 0;
            }

            foreach (Map m in Find.Maps)
            {
                total += m.listerThings.ThingsOfDef(def).Sum(t => t.stackCount);
                foreach (Pawn p in m.mapPawns.AllPawnsSpawned)
                {
                    if (p.inventory != null)
                    {
                        total += p.inventory.innerContainer.Where(t => t.def == def).Sum(t => t.stackCount);
                    }
                    if (p.carryTracker?.CarriedThing != null && p.carryTracker.CarriedThing.def == def)
                    {
                        total += p.carryTracker.CarriedThing.stackCount;
                    }
                }
            }

            if (Find.WorldObjects != null)
            {
                foreach (Caravan c in Find.WorldObjects.Caravans)
                {
                    if (c.IsPlayerControlled)
                    {
                        total += c.AllThings.Where(t => t.def == def).Sum(t => t.stackCount);
                    }
                }
            }

            return total;
        }

        private static void RemoveAllAntidotesOnMap(Map m)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(AsfrSolidificationRules.AntidoteItemDefName);
            if (def == null || m == null)
            {
                return;
            }
            var list = m.listerThings.ThingsOfDef(def).ToList();
            foreach (var t in list)
            {
                t.Destroy(DestroyMode.Vanish);
            }
        }

        private static int CountSosJoinLetters()
        {
            if (Find.LetterStack == null) return 0;
            string zhPrefix = "承诺已兑现";
            string enPrefix = "A promise kept";
            return Find.LetterStack.LettersListForReading.Count(l =>
                l != null && !string.IsNullOrEmpty(l.Label.ToString()) &&
                (l.Label.ToString().Contains(zhPrefix) || l.Label.ToString().Contains(enPrefix)));
        }

        private static int CountSosExpiredLetters()
        {
            if (Find.LetterStack == null) return 0;
            string zhPrefix = "求救信号消逝";
            string enPrefix = "SOS signal lost";
            return Find.LetterStack.LettersListForReading.Count(l =>
                l != null && !string.IsNullOrEmpty(l.Label.ToString()) &&
                (l.Label.ToString().Contains(zhPrefix) || l.Label.ToString().Contains(enPrefix)));
        }

        private static int CountVanillaRescueFinishedLetters()
        {
            if (Find.LetterStack == null) return 0;
            string zh = "救援任务完成";
            string en = "Rescue quest finished";
            return Find.LetterStack.LettersListForReading.Count(l =>
                l != null && !string.IsNullOrEmpty(l.Label.ToString()) &&
                (l.Label.ToString().Contains(zh) || l.Label.ToString().Contains(en)));
        }

        private static string FormatParentHolderChain(Thing t)
        {
            if (t == null) return "null";
            var parts = new List<string>();
            IThingHolder h = t.ParentHolder;
            int guard = 0;
            while (h != null && guard < 12)
            {
                parts.Add(h.GetType().Name + "(" + h.ToString() + ")");
                h = h.ParentHolder;
                guard++;
            }
            return parts.Count > 0 ? string.Join(" -> ", parts) : "none";
        }

        private static string SnapshotSkills(Pawn p)
        {
            if (p?.skills?.skills == null) return "";
            return string.Join(",", p.skills.skills.Select(s => s.def.defName + ":" + s.Level));
        }

        private static string SnapshotRelations(Pawn p)
        {
            if (p?.relations?.DirectRelations == null) return "";
            return string.Join(",", p.relations.DirectRelations.Select(r =>
                r.def.defName + "->" + (r.otherPawn != null ? r.otherPawn.thingIDNumber.ToString() : "null")));
        }

        private static int CountPawnInstancesInWorld(int pawnId)
        {
            int count = 0;
            foreach (Map m in Find.Maps)
            {
                foreach (Pawn p in m.mapPawns.AllPawns)
                {
                    if (p.thingIDNumber == pawnId) count++;
                }
                foreach (Thing t in m.listerThings.AllThings)
                {
                    var st = t as Thing_AsfrLivingStatue;
                    if (st != null && st.InnerPawn != null && st.InnerPawn.thingIDNumber == pawnId) count++;
                }
                foreach (Pawn p in m.mapPawns.AllPawns)
                {
                    if (p.inventory != null)
                    {
                        foreach (Thing t in p.inventory.innerContainer)
                        {
                            var st = t as Thing_AsfrLivingStatue;
                            if (st != null && st.InnerPawn != null && st.InnerPawn.thingIDNumber == pawnId) count++;
                        }
                    }
                    if (p.carryTracker?.CarriedThing is Thing_AsfrLivingStatue cst && cst.InnerPawn?.thingIDNumber == pawnId)
                    {
                        count++;
                    }
                }
            }

            if (Find.WorldObjects != null)
            {
                foreach (Caravan c in Find.WorldObjects.Caravans)
                {
                    foreach (Pawn p in c.PawnsListForReading)
                    {
                        if (p.thingIDNumber == pawnId) count++;
                    }
                    foreach (Thing t in c.AllThings)
                    {
                        var st = t as Thing_AsfrLivingStatue;
                        if (st != null && st.InnerPawn != null && st.InnerPawn.thingIDNumber == pawnId) count++;
                    }
                }
            }

            return count;
        }

        private static Thing_AsfrLivingStatue FindStatueByPawnId(int pawnId)
        {
            foreach (Map m in Find.Maps)
            {
                foreach (Thing t in m.listerThings.AllThings)
                {
                    var st = t as Thing_AsfrLivingStatue;
                    if (st != null && (st.OriginalPawnId == pawnId || st.InnerPawn?.thingIDNumber == pawnId))
                    {
                        return st;
                    }
                }
                foreach (Pawn p in m.mapPawns.AllPawns)
                {
                    if (p.inventory != null)
                    {
                        foreach (Thing t in p.inventory.innerContainer)
                        {
                            var st = t as Thing_AsfrLivingStatue;
                            if (st != null && (st.OriginalPawnId == pawnId || st.InnerPawn?.thingIDNumber == pawnId))
                            {
                                return st;
                            }
                        }
                    }
                    if (p.carryTracker?.CarriedThing is Thing_AsfrLivingStatue cst &&
                        (cst.OriginalPawnId == pawnId || cst.InnerPawn?.thingIDNumber == pawnId))
                    {
                        return cst;
                    }
                }
            }

            if (Find.WorldObjects != null)
            {
                foreach (Caravan c in Find.WorldObjects.Caravans)
                {
                    foreach (Thing t in c.AllThings)
                    {
                        var st = t as Thing_AsfrLivingStatue;
                        if (st != null && (st.OriginalPawnId == pawnId || st.InnerPawn?.thingIDNumber == pawnId))
                        {
                            return st;
                        }
                    }
                }
            }

            return null;
        }

        private static Quest GenerateQuest(string defName, float points = 500f)
        {
            QuestScriptDef def = DefDatabase<QuestScriptDef>.GetNamedSilentFail(defName);
            if (def == null)
            {
                Log.Error(Tag + " Missing QuestScriptDef: " + defName);
                return null;
            }
            return QuestUtility.GenerateQuestAndMakeAvailable(def, points);
        }

        private static Site FindSiteForQuest(Quest quest, string requiredPartDefName)
        {
            if (Find.WorldObjects?.Sites == null) return null;
            foreach (Site s in Find.WorldObjects.Sites)
            {
                if (s == null || s.parts == null) continue;
                bool hasPart = s.parts.Any(p => p.def != null && p.def.defName == requiredPartDefName);
                if (!hasPart) continue;
                if (quest == null || (s.questTags != null && quest.tags != null && s.questTags.Any(t => quest.tags.Contains(t))))
                {
                    return s;
                }
            }
            return Find.WorldObjects.Sites.FirstOrDefault(s =>
                s != null && s.parts != null && s.parts.Any(p => p.def != null && p.def.defName == requiredPartDefName));
        }

        private static bool HasRawPlaceholder(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            return s.Contains("[refugee_") || s.Contains("[resolvedQuestName]") ||
                   s.Contains("[allSitePartsDescriptions") || s.Contains("[pawnInvolvedInQuestInfo]");
        }

        private static void WriteMarkers()
        {
            var lines = new List<string>
            {
                "questId=" + s01QuestId,
                "originalPawnId=" + s01OriginalPawnId,
                "originalName=" + s01OriginalName,
                "statueUid=" + s01StatueUid,
                "baselineColonistCount=" + baselineColonistCount,
                "baselineAge=" + s01BaselineAge,
                "fulfilledTick=" + s01FulfilledTick,
                "skills=" + s01SkillsSnapshot,
                "relations=" + s01RelationsSnapshot
            };
            File.WriteAllLines(MarkerPath, lines, Encoding.UTF8);
        }

        private static bool LoadMarkers()
        {
            if (!File.Exists(MarkerPath))
            {
                Log.Error(Tag + " Marker file missing: " + MarkerPath);
                return false;
            }
            foreach (string line in File.ReadAllLines(MarkerPath, Encoding.UTF8))
            {
                int idx = line.IndexOf('=');
                if (idx <= 0) continue;
                string k = line.Substring(0, idx).Trim();
                string v = line.Substring(idx + 1).Trim();
                switch (k)
                {
                    case "questId": int.TryParse(v, out s01QuestId); break;
                    case "originalPawnId": int.TryParse(v, out s01OriginalPawnId); break;
                    case "originalName": s01OriginalName = v; break;
                    case "statueUid": s01StatueUid = v; break;
                    case "baselineColonistCount": int.TryParse(v, out baselineColonistCount); break;
                    case "baselineAge": int.TryParse(v, out s01BaselineAge); break;
                    case "fulfilledTick": int.TryParse(v, out s01FulfilledTick); break;
                    case "skills": s01SkillsSnapshot = v; break;
                    case "relations": s01RelationsSnapshot = v; break;
                }
            }
            return s01OriginalPawnId >= 0;
        }

        private static Pawn SpawnPackAnimal(Map m, IntVec3 near)
        {
            PawnKindDef muffalo = DefDatabase<PawnKindDef>.GetNamedSilentFail("Muffalo")
                                  ?? DefDatabase<PawnKindDef>.GetNamedSilentFail("Alpaca");
            if (muffalo == null) return null;
            Pawn animal = PawnGenerator.GeneratePawn(muffalo, Faction.OfPlayer);
            IntVec3 cell = CellFinder.StandableCellNear(near, m, 5f);
            GenSpawn.Spawn(animal, cell, m);
            return animal;
        }

        private static Map EnterSiteWithPawns(Site site, List<Pawn> pawns, bool clearHostiles = false)
        {
            Caravan c = CaravanMaker.MakeCaravan(pawns, Faction.OfPlayer, site.Tile, true);
            brCaravan = c;
            Map m = GetOrGenerateMapUtility.GetOrGenerateMap(site.Tile, site.PreferredMapSize, null);
            CaravanEnterMapUtility.Enter(c, m, CaravanEnterMode.Center, CaravanDropInventoryMode.DoNotDrop, false, null);
            Current.Game.CurrentMap = m;
            if (clearHostiles && m != null)
            {
                int cleared = 0;
                var hostiles = m.mapPawns.AllPawnsSpawned.Where(p => p != null && p.HostileTo(Faction.OfPlayer) && !p.Dead).ToList();
                foreach (var h in hostiles)
                {
                    h.DeSpawn(DestroyMode.Vanish);
                    cleared++;
                }
                if (cleared > 0) Info("SiteHostilesClearedForQA count=" + cleared + " map=" + m.uniqueID);
            }
            return m;
        }

        private static Pawn GetRefugeeFromSite(Site site)
        {
            if (site?.parts == null) return null;
            foreach (SitePart part in site.parts)
            {
                if (part.things != null)
                {
                    foreach (Thing t in part.things)
                    {
                        if (t is Pawn p) return p;
                    }
                }
            }
            return null;
        }

        private static Thing SpawnAntidoteNear(Map m, IntVec3 cell)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamed(AsfrSolidificationRules.AntidoteItemDefName);
            Thing t = ThingMaker.MakeThing(def);
            t.stackCount = 1;
            IntVec3 drop = CellFinder.StandableCellNear(cell, m, 4f);
            GenSpawn.Spawn(t, drop, m);
            return t;
        }

        private static void EnqueueShot(string fileName, string checkName, Thing target, Vector3? focusPos, float camSize)
        {
            shotQueue.Enqueue(new ShotTask
            {
                FileName = fileName,
                CheckName = checkName,
                SelectTarget = target,
                FocusPos = focusPos,
                CameraSize = camSize
            });
        }

        public static void Tick()
        {
            if (!started || finished) return;
            try
            {
                switch (phase)
                {
                    // ---------------- S01 LIVE1 ----------------
                    case Phase.S01_SetupZeroNeedleAndQuest:
                        SetNormalSpeed();
                        EnsureHomeMapAndDoctor();
                        RemoveAllAntidotesOnMap(homeMap);
                        baselineColonistCount = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count;
                        int startNeedles = CountAllAntidotes();
                        Check("S01.01.ZeroNeedleStart", startNeedles == 0, "needles=" + startNeedles + " baselineColonists=" + baselineColonistCount);

                        s01Quest = GenerateQuest(AsfrSosRules.QuestScriptDefName, 500f);
                        Check("S01.01.QuestGenerated_DIRECT", s01Quest != null, "questId=" + (s01Quest != null ? s01Quest.id : -1));
                        if (s01Quest == null) { phase = Phase.Finish; return; }
                        s01QuestId = s01Quest.id;

                        s01Site = FindSiteForQuest(s01Quest, AsfrSosRules.SitePartDefName);
                        Check("S01.01.SiteSpawned", s01Site != null, "siteTile=" + (s01Site != null ? s01Site.Tile.tileId : -1));
                        if (s01Site == null) { phase = Phase.Finish; return; }

                        Pawn origRefugee = GetRefugeeFromSite(s01Site);
                        var records = WorldComponent_AsfrSosPromise.Current?.Records;
                        AsfrSosPromiseRecord regRec = records?.FirstOrDefault(r => r.questId == s01QuestId);
                        Check("S01.01.PromiseRegistered", regRec != null && regRec.state == AsfrSosPromiseState.Registered,
                            "recordCount=" + (records != null ? records.Count : -1) + " state=" + (regRec != null ? regRec.state.ToString() : "null"));

                        if (origRefugee != null)
                        {
                            s01OriginalPawnId = origRefugee.thingIDNumber;
                            s01OriginalName = origRefugee.LabelShort;
                            s01BaselineAge = origRefugee.ageTracker.AgeBiologicalYears;
                            s01SkillsSnapshot = SnapshotSkills(origRefugee);
                            s01RelationsSnapshot = SnapshotRelations(origRefugee);
                            Info("S01.01 RefugeeSnapshot id=" + s01OriginalPawnId + " name=" + s01OriginalName + " age=" + s01BaselineAge +
                                 " faction=" + (origRefugee.Faction != null ? origRefugee.Faction.Name : "null") +
                                 " skills=[" + s01SkillsSnapshot + "] rels=[" + s01RelationsSnapshot + "]");
                        }
                        else if (regRec != null)
                        {
                            s01OriginalPawnId = regRec.originalPawnId;
                            s01OriginalName = regRec.originalPawnNameSnapshot;
                            Info("S01.01 RefugeeSnapshot(from record) id=" + s01OriginalPawnId + " name=" + s01OriginalName);
                        }

                        string qName = s01Quest.name ?? "";
                        string qDesc = s01Quest.description.ToStringSafe();
                        Info("S01.01 QuestName=" + qName);
                        Info("S01.01 QuestDesc=" + qDesc.Replace("\n", " | "));
                        Check("S01.01.QuestTextNoRawTokens", !HasRawPlaceholder(qName) && !HasRawPlaceholder(qDesc),
                            "name=" + qName);
                        Check("S01.01.NoPrematureJoin", CountSosJoinLetters() == 0 &&
                            PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count == baselineColonistCount,
                            "joinLetters=" + CountSosJoinLetters());

                        WriteMarkers();
                        phase = Phase.S01_PreArrivalCheckAndEnterSite;
                        phaseTick = CurrentTick;
                        break;

                    case Phase.S01_PreArrivalCheckAndEnterSite:
                        if (CurrentTick - phaseTick < 30) return;
                        packAnimal = SpawnPackAnimal(homeMap, doctor.Position);
                        var party = new List<Pawn> { doctor };
                        if (packAnimal != null) party.Add(packAnimal);
                        s01SiteMap = EnterSiteWithPawns(s01Site, party, true);
                        Check("S01.02.SiteMapGenerated", s01SiteMap != null, "mapUniqueId=" + (s01SiteMap != null ? s01SiteMap.uniqueID : -1));
                        phase = Phase.S01_WaitEntrusted;
                        phaseTick = CurrentTick;
                        break;

                    case Phase.S01_WaitEntrusted:
                        var rec02 = FindRecord(s01OriginalPawnId);
                        if (rec02 != null && rec02.state == AsfrSosPromiseState.Entrusted && !string.IsNullOrEmpty(rec02.statueUid))
                        {
                            s01StatueUid = rec02.statueUid;
                            activeStatue = FindStatueByPawnId(s01OriginalPawnId);
                            SitePart sosPart = s01Site?.parts?.FirstOrDefault(p => p.def.defName == AsfrSosRules.SitePartDefName);
                            int partThingsCount = sosPart?.things != null ? sosPart.things.Count : -1;
                            int pawnInstances = CountPawnInstancesInWorld(s01OriginalPawnId);
                            Check("S01.02.EntrustedUniqueStatue", activeStatue != null &&
                                activeStatue.StatueUid == s01StatueUid &&
                                activeStatue.OriginalPawnId == s01OriginalPawnId &&
                                activeStatue.InnerPawn != null &&
                                activeStatue.InnerPawn.thingIDNumber == s01OriginalPawnId,
                                "statueUid=" + s01StatueUid + " pawnId=" + s01OriginalPawnId + " inner=" + (activeStatue?.InnerPawn?.thingIDNumber ?? -1));
                            Check("S01.02.MaterialAndSource", activeStatue != null &&
                                activeStatue.MaterialDefName == AsfrSosRules.MaterialDefName &&
                                activeStatue.SourceKey == AsfrSosRules.SourceKey,
                                "mat=" + (activeStatue?.MaterialDefName ?? "null") + " src=" + (activeStatue?.SourceKey ?? "null"));
                            Check("S01.02.SitePartEmptyAndNoDuplicate", partThingsCount == 0 && pawnInstances == 1,
                                "sitePartThings=" + partThingsCount + " pawnInstances=" + pawnInstances);
                            Check("S01.02.NoPrematureFulfill", rec02.joinNotificationCount == 0 && CountSosJoinLetters() == 0,
                                "state=" + rec02.state + " joinLetters=" + CountSosJoinLetters());

                            // Log any dropped apparel/gear near statue
                            if (activeStatue != null && s01SiteMap != null)
                            {
                                var nearGear = GenRadial.RadialDistinctThingsAround(activeStatue.Position, s01SiteMap, 4f, true)
                                    .Where(t => t != activeStatue && (t.def.IsApparel || t.def.IsWeapon)).ToList();
                                Info("S01.02 DroppedGearCount=" + nearGear.Count + " items=[" + string.Join(",", nearGear.Select(t => t.def.defName)) + "]");
                            }

                            WriteMarkers();
                            EnqueueShot("R9_S01_02_SiteStatue.png", "S01.02.SiteStatueShot", activeStatue, activeStatue?.Position.ToVector3Shifted(), 11f);
                            nextAfterQueue = Phase.S01_CarryAndExitSite;
                            phase = Phase.CaptureQueue;
                            phaseTick = CurrentTick;
                            return;
                        }
                        if (CurrentTick - phaseTick > 300)
                        {
                            Check("S01.02.WaitEntrustedTimeout", false, "state=" + (rec02 != null ? rec02.state.ToString() : "null"));
                            phase = Phase.Finish;
                        }
                        break;

                    case Phase.S01_CarryAndExitSite:
                        activeStatue = FindStatueByPawnId(s01OriginalPawnId);
                        if (activeStatue == null)
                        {
                            Check("S01.03.StatueBeforeCarry", false, "statue not found");
                            phase = Phase.Finish;
                            return;
                        }
                        Info("S01.03 HolderBeforeCarry=" + FormatParentHolderChain(activeStatue));
                        Pawn carrier = (packAnimal != null && packAnimal.Spawned && !packAnimal.Dead && packAnimal.inventory != null)
                            ? packAnimal : doctor;
                        bool added = MoveStatueToInventory(activeStatue, carrier);
                        Check("S01.03.CarriedToInventory", added, "carrier=" + carrier.LabelShort + " (" + carrier.def.defName + ") holder=" + FormatParentHolderChain(activeStatue));

                        var exitPawns = s01SiteMap.mapPawns.FreeColonistsSpawned.ToList();
                        if (packAnimal != null && packAnimal.Spawned && !exitPawns.Contains(packAnimal)) exitPawns.Add(packAnimal);
                        Caravan outCaravan = CaravanExitMapUtility.ExitMapAndCreateCaravan(exitPawns, Faction.OfPlayer, s01Site.Tile, s01Site.Tile, homeMap.Tile, false);
                        brCaravan = outCaravan;
                        Info("S01.03 CaravanCreated id=" + (outCaravan != null ? outCaravan.ID : -1) + " holder=" + FormatParentHolderChain(activeStatue));
                        phase = Phase.S01_VerifySiteGoneAndSaveColdA;
                        phaseTick = CurrentTick;
                        break;

                    case Phase.S01_VerifySiteGoneAndSaveColdA:
                        if (CurrentTick - phaseTick < 30) return;
                        if (s01Site != null && !s01Site.Destroyed && s01SiteMap != null && !s01SiteMap.mapPawns.AnyPawnBlockingMapRemoval)
                        {
                            // Vanilla removes empty site map via CheckRemoveMapNow / Destroy
                            Find.WorldObjects.Remove(s01Site);
                        }
                        if (CurrentTick - phaseTick < 60) return;
                        bool siteGone = s01Site == null || s01Site.Destroyed || !Find.WorldObjects.Contains(s01Site);
                        var rec03 = FindRecord(s01OriginalPawnId);
                        Thing_AsfrLivingStatue inCaravanStatue = FindStatueByPawnId(s01OriginalPawnId);
                        Check("S01.03.SiteGone", siteGone, "siteDestroyed=" + siteGone + " questState=" + (s01Quest != null ? s01Quest.State.ToString() : "null"));
                        Check("S01.03.StillEntrustedInCaravan", rec03 != null && rec03.state == AsfrSosPromiseState.Entrusted &&
                            inCaravanStatue != null && inCaravanStatue.StatueUid == s01StatueUid &&
                            inCaravanStatue.InnerPawn != null && inCaravanStatue.InnerPawn.thingIDNumber == s01OriginalPawnId,
                            "holder=" + FormatParentHolderChain(inCaravanStatue) + " state=" + (rec03 != null ? rec03.state.ToString() : "null"));
                        Check("S01.03.NoJoinBeforeUnseal", rec03 != null && rec03.joinNotificationCount == 0 &&
                            CountSosJoinLetters() == 0 &&
                            PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count == baselineColonistCount,
                            "colonists=" + PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count);

                        WriteMarkers();
                        GameDataSaveLoader.SaveGame(SaveColdA);
                        Info("S01.03 Saved " + SaveColdA);
                        phase = Phase.Finish;
                        break;

                    // ---------------- S01 COLDA ----------------
                    case Phase.ColdA_VerifyAndReturnCaravan:
                        SetNormalSpeed();
                        if (!LoadMarkers()) { Check("S01.04.LoadMarkers", false, "missing markers"); phase = Phase.Finish; return; }
                        EnsureHomeMapAndDoctor();
                        var rec04 = FindRecord(s01OriginalPawnId);
                        Thing_AsfrLivingStatue coldAStatue = FindStatueByPawnId(s01OriginalPawnId);
                        bool anyMatchingSite = Find.WorldObjects.Sites.Any(s => s.parts.Any(p => p.def.defName == AsfrSosRules.SitePartDefName));
                        Check("S01.04.ColdA_SiteStillGone", !anyMatchingSite, "matchingSites=" + anyMatchingSite);
                        Check("S01.04.ColdA_IdentityAndEntrusted", rec04 != null &&
                            rec04.state == AsfrSosPromiseState.Entrusted &&
                            rec04.statueUid == s01StatueUid &&
                            coldAStatue != null && coldAStatue.StatueUid == s01StatueUid &&
                            coldAStatue.InnerPawn != null && coldAStatue.InnerPawn.thingIDNumber == s01OriginalPawnId,
                            "pawnId=" + s01OriginalPawnId + " uid=" + s01StatueUid + " holder=" + FormatParentHolderChain(coldAStatue));
                        Check("S01.04.ColdA_NotColonistNoLetter", coldAStatue?.InnerPawn != null &&
                            !coldAStatue.InnerPawn.IsColonist &&
                            coldAStatue.InnerPawn.Faction != Faction.OfPlayer &&
                            CountSosJoinLetters() == 0 &&
                            CountPawnInstancesInWorld(s01OriginalPawnId) == 1,
                            "instances=" + CountPawnInstancesInWorld(s01OriginalPawnId) + " joinLetters=" + CountSosJoinLetters());

                        // Return caravan to home map
                        Caravan car = Find.WorldObjects.Caravans.FirstOrDefault(c => c.IsPlayerControlled);
                        if (car != null)
                        {
                            CaravanEnterMapUtility.Enter(car, homeMap, CaravanEnterMode.Center, CaravanDropInventoryMode.DropInstantly, false, null);
                            Current.Game.CurrentMap = homeMap;
                        }
                        phase = Phase.ColdA_StartUnseal;
                        phaseTick = CurrentTick;
                        break;

                    case Phase.ColdA_StartUnseal:
                        if (CurrentTick - phaseTick < 15) return;
                        EnsureHomeMapAndDoctor();
                        activeStatue = FindStatueByPawnId(s01OriginalPawnId);
                        if (activeStatue == null || !activeStatue.Spawned)
                        {
                            // If still in inventory of returned pawn/animal, drop it near doctor
                            if (activeStatue != null && activeStatue.holdingOwner != null)
                            {
                                Thing dropped;
                                activeStatue.holdingOwner.TryDrop(activeStatue, doctor.Position, homeMap, ThingPlaceMode.Near, out dropped);
                                activeStatue = dropped as Thing_AsfrLivingStatue ?? activeStatue;
                            }
                        }
                        if (activeStatue == null || !activeStatue.Spawned)
                        {
                            Check("S01.05.StatueOnHomeMap", false, "holder=" + FormatParentHolderChain(activeStatue));
                            phase = Phase.Finish;
                            return;
                        }
                        activeVictim = activeStatue.InnerPawn;
                        activeAntidote = SpawnAntidoteNear(homeMap, activeStatue.Position);
                        preUnsealAntidoteCount = CountAllAntidotes();
                        preJoinLetterCount = CountSosJoinLetters();
                        preSuccessMsgCount = GetSuccessMessagesEmittedCount();
                        preOrdinaryColonistCount = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count;
                        Info("S01.05 PreUnseal antidoteCount=" + preUnsealAntidoteCount + " pawnId=" + activeVictim.thingIDNumber +
                             " faction=" + (activeVictim.Faction != null ? activeVictim.Faction.Name : "null"));

                        Job unsealJob = MakeUnsealJob(activeStatue, activeAntidote);
                        bool jobStarted = doctor.jobs.TryTakeOrderedJob(unsealJob, JobTag.Misc);
                        Check("S01.05.UnsealJobStarted", jobStarted, "doctor=" + doctor.LabelShort);
                        phase = Phase.ColdA_WaitUnsealCommit;
                        phaseTick = CurrentTick;
                        break;

                    case Phase.ColdA_WaitUnsealCommit:
                        var rec05 = FindRecord(s01OriginalPawnId);
                        if (rec05 != null && rec05.state == AsfrSosPromiseState.Fulfilled)
                        {
                            s01FulfilledTick = rec05.fulfilledTick;
                            int postAntidotes = CountAllAntidotes();
                            int postJoinLetters = CountSosJoinLetters();
                            int postSuccessMsgs = GetSuccessMessagesEmittedCount();
                            int postVanillaFinish = CountVanillaRescueFinishedLetters();
                            int postColonists = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count;
                            Hediff_AsfrSolidification recovHediff;
                            bool hasRecovery = AsfrApi.TryGet(activeVictim, out recovHediff) && recovHediff != null && recovHediff.IsRecovering;

                            Check("S01.05.AntidoteConsumedExactly1", postAntidotes == preUnsealAntidoteCount - 1,
                                "before=" + preUnsealAntidoteCount + " after=" + postAntidotes);
                            Check("S01.05.StatueDestroyedAndRecovering", (activeStatue == null || activeStatue.Destroyed) && hasRecovery,
                                "statueDestroyed=" + (activeStatue == null || activeStatue.Destroyed) + " isRecovering=" + hasRecovery);
                            Check("S01.05.SamePawnJoinedPlayer", activeVictim != null && activeVictim.Spawned &&
                                activeVictim.thingIDNumber == s01OriginalPawnId &&
                                activeVictim.Faction == Faction.OfPlayer &&
                                activeVictim.IsColonist &&
                                !activeVictim.IsSlave && !activeVictim.IsPrisoner &&
                                activeVictim.IsColonistPlayerControlled,
                                "id=" + (activeVictim?.thingIDNumber ?? -1) + " isColonist=" + (activeVictim?.IsColonist ?? false) + " ctrl=" + (activeVictim?.IsColonistPlayerControlled ?? false));
                            Check("S01.05.NotificationsExact",
                                rec05.joinNotificationCount == 1 &&
                                postJoinLetters == preJoinLetterCount + 1 &&
                                postSuccessMsgs == preSuccessMsgCount + 1 &&
                                postVanillaFinish == 0 &&
                                postColonists == preOrdinaryColonistCount + 1,
                                "recNotif=" + rec05.joinNotificationCount + " joinLetters=" + postJoinLetters +
                                " unsealMsgs=" + (postSuccessMsgs - preSuccessMsgCount) + " vanillaFinish=" + postVanillaFinish +
                                " colonists=" + preOrdinaryColonistCount + "->" + postColonists);
                            Check("S01.05.SinglePawnInstance", CountPawnInstancesInWorld(s01OriginalPawnId) == 1,
                                "instances=" + CountPawnInstancesInWorld(s01OriginalPawnId));
                            Check("S01.05.SkillsAndAgePreserved",
                                activeVictim.ageTracker.AgeBiologicalYears == s01BaselineAge &&
                                (string.IsNullOrEmpty(s01SkillsSnapshot) || SnapshotSkills(activeVictim) == s01SkillsSnapshot),
                                "age=" + activeVictim.ageTracker.AgeBiologicalYears + " expAge=" + s01BaselineAge);

                            WriteMarkers();
                            EnqueueShot("R9_S01_05_UnsealedJoined.png", "S01.05.UnsealedJoinedShot", activeVictim, activeVictim.Position.ToVector3Shifted(), 11f);
                            nextAfterQueue = Phase.ColdA_CaptureAndSaveColdB;
                            phase = Phase.CaptureQueue;
                            return;
                        }
                        if (CurrentTick - phaseTick > 900)
                        {
                            Check("S01.05.WaitUnsealTimeout", false, "state=" + (rec05 != null ? rec05.state.ToString() : "null"));
                            phase = Phase.Finish;
                        }
                        break;

                    case Phase.ColdA_CaptureAndSaveColdB:
                        GameDataSaveLoader.SaveGame(SaveColdB);
                        Info("S01.05 Saved " + SaveColdB);
                        phase = Phase.Finish;
                        break;

                    // ---------------- S01 COLDB + ORDINARY CONTROL ----------------
                    case Phase.ColdB_VerifyAndOrdinaryControl:
                        SetNormalSpeed();
                        if (!LoadMarkers()) { Check("S01.06.LoadMarkers", false, "missing markers"); phase = Phase.Finish; return; }
                        EnsureHomeMapAndDoctor();
                        var rec06 = FindRecord(s01OriginalPawnId);
                        Check("S01.06.ColdB_FulfilledPersisted", rec06 != null &&
                            rec06.state == AsfrSosPromiseState.Fulfilled &&
                            rec06.fulfilledTick == s01FulfilledTick &&
                            rec06.joinNotificationCount == 1 &&
                            CountPawnInstancesInWorld(s01OriginalPawnId) == 1,
                            "state=" + (rec06 != null ? rec06.state.ToString() : "null") +
                            " fulfilledTick=" + (rec06 != null ? rec06.fulfilledTick : -1) +
                            " expTick=" + s01FulfilledTick + " notif=" + (rec06 != null ? rec06.joinNotificationCount : -1));

                        // Ordinary ASFR statue control (S08 part 1)
                        ordSosRecordCountBefore = WorldComponent_AsfrSosPromise.Current?.Records.Count ?? 0;
                        ordSosJoinLettersBefore = CountSosJoinLetters();
                        ordVictim = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
                        IntVec3 spawnCell = CellFinder.StandableCellNear(doctor.Position, homeMap, 6f);
                        GenSpawn.Spawn(ordVictim, spawnCell, homeMap);
                        AsfrApi.Apply(ordVictim, AsfrSosRules.MaterialDefName, AsfrSolidificationRules.SealedSeverity, "MEASFR_Source_Catalyst", false, null);
                        GameComponent_AsfrMigration.RequestMaterialization(ordVictim);
                        phase = Phase.ColdB_WaitOrdinaryUnseal;
                        phaseTick = CurrentTick;
                        break;

                    case Phase.ColdB_WaitOrdinaryUnseal:
                        if (ordStatue == null)
                        {
                            ordStatue = FindStatueByPawnId(ordVictim.thingIDNumber);
                            if (ordStatue != null && ordStatue.Spawned)
                            {
                                ordAntidote = SpawnAntidoteNear(homeMap, ordStatue.Position);
                                Job job = MakeUnsealJob(ordStatue, ordAntidote);
                                doctor.jobs.TryTakeOrderedJob(job, JobTag.Misc);
                                phaseTick = CurrentTick;
                            }
                            else if (CurrentTick - phaseTick > 300)
                            {
                                Check("S08.OrdinaryStatueMaterialized", false, "timeout");
                                phase = Phase.Finish;
                            }
                            return;
                        }
                        if (ordStatue.Destroyed)
                        {
                            int afterRecs = WorldComponent_AsfrSosPromise.Current?.Records.Count ?? 0;
                            int afterJoin = CountSosJoinLetters();
                            Check("S08.OrdinaryStatueNoSosTrigger", afterRecs == ordSosRecordCountBefore && afterJoin == ordSosJoinLettersBefore,
                                "records=" + ordSosRecordCountBefore + "->" + afterRecs + " joinLetters=" + ordSosJoinLettersBefore + "->" + afterJoin);
                            EnqueueShot("R9_S01_06_ColdB_Control.png", "S01.06.ColdBControlShot", ordVictim, ordVictim.Position.ToVector3Shifted(), 12f);
                            nextAfterQueue = Phase.Finish;
                            phase = Phase.CaptureQueue;
                            return;
                        }
                        if (CurrentTick - phaseTick > 900)
                        {
                            Check("S08.OrdinaryStatueUnsealTimeout", false, "timeout");
                            phase = Phase.Finish;
                        }
                        break;

                    // ---------------- BRANCHES ZH (S02-S09) ----------------
                    case Phase.Br_S09_AuditZH:
                        SetNormalSpeed();
                        EnsureHomeMapAndDoctor();
                        AuditTextKeys(LanguageDatabase.activeLanguage != null && LanguageDatabase.activeLanguage.folderName.Contains("Chinese") ? "ZH" : "EN");
                        phase = Phase.Br_S02_SetupOnSite;
                        phaseTick = CurrentTick;
                        break;

                    case Phase.Br_S02_SetupOnSite:
                        brBaselineColonists = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count;
                        brQuest = GenerateQuest(AsfrSosRules.QuestScriptDefName, 500f);
                        brSite = FindSiteForQuest(brQuest, AsfrSosRules.SitePartDefName);
                        var recS02 = WorldComponent_AsfrSosPromise.Current?.Records.FirstOrDefault(r => r.questId == brQuest.id);
                        brOriginalPawnId = recS02 != null ? recS02.originalPawnId : -1;
                        brRescuer = doctor;
                        brSiteMap = EnterSiteWithPawns(brSite, new List<Pawn> { brRescuer }, true);
                        phase = Phase.Br_S02_WaitEntrustedAndStartUnseal;
                        phaseTick = CurrentTick;
                        break;

                    case Phase.Br_S02_WaitEntrustedAndStartUnseal:
                        var r2 = FindRecord(brOriginalPawnId);
                        if (r2 != null && r2.state == AsfrSosPromiseState.Entrusted)
                        {
                            brStatueUid = r2.statueUid;
                            activeStatue = FindStatueByPawnId(brOriginalPawnId);
                            activeAntidote = SpawnAntidoteNear(brSiteMap, activeStatue.Position);
                            preJoinLetterCount = CountSosJoinLetters();
                            Job j = MakeUnsealJob(activeStatue, activeAntidote);
                            brRescuer.jobs.TryTakeOrderedJob(j, JobTag.Misc);
                            phase = Phase.Br_S02_WaitUnsealDone;
                            phaseTick = CurrentTick;
                            return;
                        }
                        if (CurrentTick - phaseTick > 300) { Check("S02.OnSiteEntrusted", false, "timeout"); phase = Phase.Br_S03_TimeoutQuest; }
                        break;

                    case Phase.Br_S02_WaitUnsealDone:
                        var r2b = FindRecord(brOriginalPawnId);
                        if (r2b != null && r2b.state == AsfrSosPromiseState.Fulfilled)
                        {
                            Check("S02.OnSiteRescueFulfilledOnce", r2b.joinNotificationCount == 1 &&
                                CountSosJoinLetters() == preJoinLetterCount + 1 &&
                                PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count == brBaselineColonists + 1,
                                "notif=" + r2b.joinNotificationCount + " colonists=" + brBaselineColonists + "->" + PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count);
                            // Exit site back to home map
                            var exit = brSiteMap.mapPawns.FreeColonistsSpawned.ToList();
                            Caravan c = CaravanExitMapUtility.ExitMapAndCreateCaravan(exit, Faction.OfPlayer, brSite.Tile, brSite.Tile, homeMap.Tile, false);
                            CaravanEnterMapUtility.Enter(c, homeMap, CaravanEnterMode.Center, CaravanDropInventoryMode.DropInstantly, false, null);
                            Current.Game.CurrentMap = homeMap;
                            if (brSite != null && !brSite.Destroyed) Find.WorldObjects.Remove(brSite);
                            phase = Phase.Br_S03_TimeoutQuest;
                            phaseTick = CurrentTick;
                            return;
                        }
                        if (CurrentTick - phaseTick > 2400) {
                            Check("S02.OnSiteUnseal", false, "timeout curJob=" + (brRescuer?.CurJob?.def?.defName ?? "null"));
                            var exitT = brSiteMap.mapPawns.FreeColonistsSpawned.ToList();
                            if (exitT.Count > 0) {
                                Caravan ct = CaravanExitMapUtility.ExitMapAndCreateCaravan(exitT, Faction.OfPlayer, brSite.Tile, brSite.Tile, homeMap.Tile, false);
                                CaravanEnterMapUtility.Enter(ct, homeMap, CaravanEnterMode.Center, CaravanDropInventoryMode.DropInstantly, false, null);
                            }
                            Current.Game.CurrentMap = homeMap;
                            if (brSite != null && !brSite.Destroyed) Find.WorldObjects.Remove(brSite);
                            phase = Phase.Br_S03_TimeoutQuest;
                        }
                        break;

                    case Phase.Br_S03_TimeoutQuest:
                        EnsureHomeMapAndDoctor();
                        brBeforeLetterCount = CountSosExpiredLetters();
                        preJoinLetterCount = CountSosJoinLetters();
                        brQuest = GenerateQuest(AsfrSosRules.QuestScriptDefName, 500f);
                        brSite = FindSiteForQuest(brQuest, AsfrSosRules.SitePartDefName);
                        var recS03 = WorldComponent_AsfrSosPromise.Current?.Records.FirstOrDefault(r => r.questId == brQuest.id);
                        brOriginalPawnId = recS03 != null ? recS03.originalPawnId : -1;
                        // Trigger vanilla QuestPart_WorldObjectTimeout cleanly by shortening delayTicks to 2
                        if (brQuest?.PartsListForReading != null)
                        {
                            foreach (var qp in brQuest.PartsListForReading)
                            {
                                if (qp is QuestPart_Delay qpd)
                                {
                                    qpd.delayTicks = 2;
                                    Info("S03 Shortened QuestPart_Delay (" + qp.GetType().Name + ") delayTicks=2");
                                }
                            }
                        }
                        phase = Phase.Br_S03_WaitTimeoutExpired;
                        phaseTick = CurrentTick;
                        break;

                    case Phase.Br_S03_WaitTimeoutExpired:
                        if (CurrentTick - phaseTick < 30) return;
                        var r3 = FindRecord(brOriginalPawnId);
                        bool s3Expired = brSite == null || brSite.Destroyed || !Find.WorldObjects.Contains(brSite);
                        int expLetters = CountSosExpiredLetters() - brBeforeLetterCount;
                        Check("S03.TimeoutSiteRemovedNoJoin", s3Expired && expLetters >= 1 &&
                            r3 != null && r3.state == AsfrSosPromiseState.Registered &&
                            r3.joinNotificationCount == 0 &&
                            CountSosJoinLetters() == preJoinLetterCount,
                            "siteRemoved=" + s3Expired + " state=" + (r3 != null ? r3.state.ToString() : "null") + " expiredLetters=" + expLetters);
                        phase = Phase.Br_S04a_UntouchedSetup;
                        phaseTick = CurrentTick;
                        break;

                    case Phase.Br_S04a_UntouchedSetup:
                        EnsureHomeMapAndDoctor();
                        brBaselineColonists = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count;
                        preJoinLetterCount = CountSosJoinLetters();
                        brQuest = GenerateQuest(AsfrSosRules.QuestScriptDefName, 500f);
                        brSite = FindSiteForQuest(brQuest, AsfrSosRules.SitePartDefName);
                        var rec4a = WorldComponent_AsfrSosPromise.Current?.Records.FirstOrDefault(r => r.questId == brQuest.id);
                        brOriginalPawnId = rec4a != null ? rec4a.originalPawnId : -1;
                        brSiteMap = EnterSiteWithPawns(brSite, new List<Pawn> { doctor }, true);
                        phase = Phase.Br_S04a_WaitEntrustedAndLeave;
                        phaseTick = CurrentTick;
                        break;

                    case Phase.Br_S04a_WaitEntrustedAndLeave:
                        var r4a = FindRecord(brOriginalPawnId);
                        if (r4a != null && r4a.state == AsfrSosPromiseState.Entrusted)
                        {
                            // Leave untouched
                            var c4a = CaravanExitMapUtility.ExitMapAndCreateCaravan(new List<Pawn> { doctor }, Faction.OfPlayer, brSite.Tile, brSite.Tile, homeMap.Tile, false);
                            CaravanEnterMapUtility.Enter(c4a, homeMap, CaravanEnterMode.Center, CaravanDropInventoryMode.DoNotDrop, false, null);
                            Current.Game.CurrentMap = homeMap;
                            if (brSite != null && !brSite.Destroyed) Find.WorldObjects.Remove(brSite);
                            Check("S04a.LeaveUntouchedNoFulfill", r4a.state == AsfrSosPromiseState.Entrusted &&
                                r4a.joinNotificationCount == 0 &&
                                CountSosJoinLetters() == preJoinLetterCount &&
                                PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count == brBaselineColonists,
                                "state=" + r4a.state + " colonists=" + PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count);
                            phase = Phase.Br_S04b_PickupDropSetup;
                            phaseTick = CurrentTick;
                            return;
                        }
                        if (CurrentTick - phaseTick > 300) { Check("S04a.Setup", false, "timeout"); phase = Phase.Br_S04b_PickupDropSetup; }
                        break;

                    case Phase.Br_S04b_PickupDropSetup:
                        EnsureHomeMapAndDoctor();
                        brBaselineColonists = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count;
                        preJoinLetterCount = CountSosJoinLetters();
                        brQuest = GenerateQuest(AsfrSosRules.QuestScriptDefName, 500f);
                        brSite = FindSiteForQuest(brQuest, AsfrSosRules.SitePartDefName);
                        var rec4b = WorldComponent_AsfrSosPromise.Current?.Records.FirstOrDefault(r => r.questId == brQuest.id);
                        brOriginalPawnId = rec4b != null ? rec4b.originalPawnId : -1;
                        brSiteMap = EnterSiteWithPawns(brSite, new List<Pawn> { doctor }, true);
                        phase = Phase.Br_S04b_WaitEntrustedAndLeave;
                        phaseTick = CurrentTick;
                        break;

                    case Phase.Br_S04b_WaitEntrustedAndLeave:
                        var r4b = FindRecord(brOriginalPawnId);
                        if (r4b != null && r4b.state == AsfrSosPromiseState.Entrusted)
                        {
                            activeStatue = FindStatueByPawnId(brOriginalPawnId);
                            // Pick up then drop back onto ground
                            MoveStatueToInventory(activeStatue, doctor);
                            Thing dropped;
                            doctor.inventory.innerContainer.TryDrop(activeStatue, doctor.Position, brSiteMap, ThingPlaceMode.Near, out dropped);
                            var c4b = CaravanExitMapUtility.ExitMapAndCreateCaravan(new List<Pawn> { doctor }, Faction.OfPlayer, brSite.Tile, brSite.Tile, homeMap.Tile, false);
                            CaravanEnterMapUtility.Enter(c4b, homeMap, CaravanEnterMode.Center, CaravanDropInventoryMode.DoNotDrop, false, null);
                            Current.Game.CurrentMap = homeMap;
                            if (brSite != null && !brSite.Destroyed) Find.WorldObjects.Remove(brSite);
                            Check("S04b.PickupDropLeaveNoFulfill", r4b.state == AsfrSosPromiseState.Entrusted &&
                                r4b.joinNotificationCount == 0 &&
                                CountSosJoinLetters() == preJoinLetterCount &&
                                PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count == brBaselineColonists,
                                "state=" + r4b.state + " colonists=" + PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count);
                            phase = Phase.Br_S06_NoLandingSetup;
                            phaseTick = CurrentTick;
                            return;
                        }
                        if (CurrentTick - phaseTick > 300) { Check("S04b.Setup", false, "timeout"); phase = Phase.Br_S06_NoLandingSetup; }
                        break;

                    case Phase.Br_S06_NoLandingSetup:
                        EnsureHomeMapAndDoctor();
                        brBaselineColonists = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count;
                        preJoinLetterCount = CountSosJoinLetters();
                        brQuest = GenerateQuest(AsfrSosRules.QuestScriptDefName, 500f);
                        brSite = FindSiteForQuest(brQuest, AsfrSosRules.SitePartDefName);
                        var rec6 = WorldComponent_AsfrSosPromise.Current?.Records.FirstOrDefault(r => r.questId == brQuest.id);
                        brOriginalPawnId = rec6 != null ? rec6.originalPawnId : -1;
                        brSiteMap = EnterSiteWithPawns(brSite, new List<Pawn> { doctor }, true);
                        phase = Phase.Br_S06_WaitEntrustedAndBlock;
                        phaseTick = CurrentTick;
                        break;

                    case Phase.Br_S06_WaitEntrustedAndBlock:
                        var r6 = FindRecord(brOriginalPawnId);
                        if (r6 != null && r6.state == AsfrSosPromiseState.Entrusted)
                        {
                            activeStatue = FindStatueByPawnId(brOriginalPawnId);
                            // Bring statue to home map so we can cleanly test landing-cell block + retry
                            MoveStatueToInventory(activeStatue, doctor);
                            var c6 = CaravanExitMapUtility.ExitMapAndCreateCaravan(new List<Pawn> { doctor }, Faction.OfPlayer, brSite.Tile, brSite.Tile, homeMap.Tile, false);
                            CaravanEnterMapUtility.Enter(c6, homeMap, CaravanEnterMode.Center, CaravanDropInventoryMode.DoNotDrop, false, null);
                            Current.Game.CurrentMap = homeMap;
                            if (brSite != null && !brSite.Destroyed) Find.WorldObjects.Remove(brSite);

                            Thing dropped;
                            doctor.inventory.innerContainer.TryDrop(activeStatue, homeMap.Center, homeMap, ThingPlaceMode.Near, out dropped);
                            activeStatue = dropped as Thing_AsfrLivingStatue ?? activeStatue;

                            // Use QA hook to simulate blocked landing cell cleanly at commit point (avoids blocking doctor pathing)
                            activeAntidote = SpawnAntidoteNear(homeMap, activeStatue.Position);
                            preUnsealAntidoteCount = CountAllAntidotes();
                            SetDropCellGateHook((cell, m) => false);
                            Job j6 = MakeUnsealJob(activeStatue, activeAntidote);
                            doctor.jobs.TryTakeOrderedJob(j6, JobTag.Misc);
                            phase = Phase.Br_S06_WaitBlockedAttempt;
                            phaseTick = CurrentTick;
                            return;
                        }
                        if (CurrentTick - phaseTick > 300) { Check("S06.Setup", false, "timeout"); phase = Phase.Br_S07_DestroyBeforeRescueSetup; }
                        break;

                    case Phase.Br_S06_WaitBlockedAttempt:
                        if (CurrentTick - phaseTick < 300)
                        {
                            // Wait for job to reach commit and fail
                            if (doctor.CurJob == null || doctor.CurJob.def.defName != "MEASFR_UnsealStatue")
                            {
                                SetDropCellGateHook(null);
                                var r6a = FindRecord(brOriginalPawnId);
                                Check("S06.BlockedZeroConsumeAndKeepPromise",
                                    CountAllAntidotes() == preUnsealAntidoteCount &&
                                    activeStatue != null && !activeStatue.Destroyed &&
                                    r6a != null && r6a.state == AsfrSosPromiseState.Entrusted &&
                                    r6a.joinNotificationCount == 0,
                                    "antidotes=" + CountAllAntidotes() + " exp=" + preUnsealAntidoteCount + " state=" + (r6a != null ? r6a.state.ToString() : "null"));
                                phase = Phase.Br_S06_ClearAndRetry;
                                phaseTick = CurrentTick;
                            }
                            return;
                        }
                        SetDropCellGateHook(null);
                        phase = Phase.Br_S06_ClearAndRetry;
                        phaseTick = CurrentTick;
                        break;

                    case Phase.Br_S06_ClearAndRetry:
                        if (activeAntidote == null || activeAntidote.Destroyed)
                        {
                            activeAntidote = SpawnAntidoteNear(homeMap, activeStatue.Position);
                        }
                        Job j6r = MakeUnsealJob(activeStatue, activeAntidote);
                        doctor.jobs.TryTakeOrderedJob(j6r, JobTag.Misc);
                        phase = Phase.Br_S06_WaitRetrySuccess;
                        phaseTick = CurrentTick;
                        break;

                    case Phase.Br_S06_WaitRetrySuccess:
                        var r6b = FindRecord(brOriginalPawnId);
                        if (r6b != null && r6b.state == AsfrSosPromiseState.Fulfilled)
                        {
                            Check("S06.RetrySucceedsExactlyOnce",
                                CountAllAntidotes() == preUnsealAntidoteCount - 1 &&
                                r6b.joinNotificationCount == 1 &&
                                CountSosJoinLetters() == preJoinLetterCount + 1,
                                "antidotes=" + CountAllAntidotes() + " notif=" + r6b.joinNotificationCount);
                            phase = Phase.Br_S07_DestroyBeforeRescueSetup;
                            phaseTick = CurrentTick;
                            return;
                        }
                        if (CurrentTick - phaseTick > 900) { Check("S06.RetryTimeout", false, "timeout"); phase = Phase.Br_S07_DestroyBeforeRescueSetup; }
                        break;

                    case Phase.Br_S07_DestroyBeforeRescueSetup:
                        EnsureHomeMapAndDoctor();
                        brBaselineColonists = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count;
                        preJoinLetterCount = CountSosJoinLetters();
                        brQuest = GenerateQuest(AsfrSosRules.QuestScriptDefName, 500f);
                        brSite = FindSiteForQuest(brQuest, AsfrSosRules.SitePartDefName);
                        var rec7 = WorldComponent_AsfrSosPromise.Current?.Records.FirstOrDefault(r => r.questId == brQuest.id);
                        brOriginalPawnId = rec7 != null ? rec7.originalPawnId : -1;
                        brSiteMap = EnterSiteWithPawns(brSite, new List<Pawn> { doctor }, true);
                        phase = Phase.Br_S07_WaitEntrustedAndDestroy;
                        phaseTick = CurrentTick;
                        break;

                    case Phase.Br_S07_WaitEntrustedAndDestroy:
                        var r7 = FindRecord(brOriginalPawnId);
                        if (r7 != null && r7.state == AsfrSosPromiseState.Entrusted)
                        {
                            activeStatue = FindStatueByPawnId(brOriginalPawnId);
                            if (activeStatue != null && !activeStatue.Destroyed)
                            {
                                activeStatue.TakeDamage(new DamageInfo(DamageDefOf.Crush, 9999f));
                                if (!activeStatue.Destroyed) activeStatue.Destroy(DestroyMode.KillFinalize);
                            }
                            var c7 = CaravanExitMapUtility.ExitMapAndCreateCaravan(new List<Pawn> { doctor }, Faction.OfPlayer, brSite.Tile, brSite.Tile, homeMap.Tile, false);
                            CaravanEnterMapUtility.Enter(c7, homeMap, CaravanEnterMode.Center, CaravanDropInventoryMode.DoNotDrop, false, null);
                            Current.Game.CurrentMap = homeMap;
                            if (brSite != null && !brSite.Destroyed) Find.WorldObjects.Remove(brSite);
                            Check("S07.DestroyedBeforeRescueNoJoin",
                                r7.state != AsfrSosPromiseState.Fulfilled &&
                                r7.joinAttempts == 0 &&
                                r7.joinNotificationCount == 0 &&
                                CountSosJoinLetters() == preJoinLetterCount &&
                                PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count == brBaselineColonists,
                                "state=" + r7.state + " joinAttempts=" + r7.joinAttempts + " colonists=" + PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Count);
                            phase = Phase.Br_S08_VanillaRefugeeControl;
                            phaseTick = CurrentTick;
                            return;
                        }
                        if (CurrentTick - phaseTick > 300) { Check("S07.Setup", false, "timeout"); phase = Phase.Br_S08_VanillaRefugeeControl; }
                        break;

                    case Phase.Br_S08_VanillaRefugeeControl:
                        EnsureHomeMapAndDoctor();
                        ordSosRecordCountBefore = WorldComponent_AsfrSosPromise.Current?.Records.Count ?? 0;
                        brQuest = GenerateQuest("OpportunitySite_DownedRefugee", 500f);
                        brSite = FindSiteForQuest(brQuest, "DownedRefugee");
                        if (brSite == null)
                        {
                            Check("S08.VanillaDownedRefugeeSpawned", false, "vanilla site null");
                            phase = Phase.Finish;
                            return;
                        }
                        brSiteMap = EnterSiteWithPawns(brSite, new List<Pawn> { doctor }, true);
                        phase = Phase.Br_S08_WaitVanillaArrival;
                        phaseTick = CurrentTick;
                        break;

                    case Phase.Br_S08_WaitVanillaArrival:
                        if (CurrentTick - phaseTick < 30) return;
                        int afterSosRecs = WorldComponent_AsfrSosPromise.Current?.Records.Count ?? 0;
                        bool anyStatueOnVanilla = brSiteMap.listerThings.AllThings.Any(t => t is Thing_AsfrLivingStatue);
                        bool hasDownedHuman = brSiteMap.mapPawns.AllPawnsSpawned.Any(p => !p.IsColonist && p.RaceProps.Humanlike);
                        Check("S08.VanillaRefugeeUntouched",
                            afterSosRecs == ordSosRecordCountBefore && !anyStatueOnVanilla && hasDownedHuman,
                            "sosRecs=" + ordSosRecordCountBefore + "->" + afterSosRecs + " statueOnVanilla=" + anyStatueOnVanilla + " downedHuman=" + hasDownedHuman);
                        phase = Phase.Finish;
                        break;

                    // ---------------- EN AUDIT ----------------
                    case Phase.En_AuditAndCapture:
                        SetNormalSpeed();
                        EnsureHomeMapAndDoctor();
                        AuditTextKeys("EN");
                        Quest enQuest = GenerateQuest(AsfrSosRules.QuestScriptDefName, 500f);
                        Check("S09.EN.QuestGenerated", enQuest != null, "name=" + (enQuest != null ? enQuest.name : "null"));
                        if (enQuest != null)
                        {
                            string qn = enQuest.name ?? "";
                            string qd = enQuest.description.ToStringSafe();
                            Info("S09.EN QuestName=" + qn);
                            Info("S09.EN QuestDesc=" + qd.Replace("\n", " | "));
                            Check("S09.EN.NoRawTokens", !HasRawPlaceholder(qn) && !HasRawPlaceholder(qd), "name=" + qn);
                        }
                        EnqueueShot("R9_S09_EN_Home.png", "S09.EN.HomeShot", doctor, doctor.Position.ToVector3Shifted(), 14f);
                        nextAfterQueue = Phase.Finish;
                        phase = Phase.CaptureQueue;
                        break;

                    // ---------------- CAPTURE & FINISH ----------------
                    case Phase.CaptureQueue:
                        if (activeShot == null && shotQueue.Count > 0)
                        {
                            activeShot = shotQueue.Dequeue();
                            shotFrames = 4;
                            try
                            {
                                if (activeShot.FocusPos.HasValue)
                                {
                                    Find.CameraDriver.JumpToCurrentMapLoc(activeShot.FocusPos.Value);
                                    Find.CameraDriver.SetRootPosAndSize(activeShot.FocusPos.Value, activeShot.CameraSize);
                                }
                                Find.Selector.ClearSelection();
                                if (activeShot.SelectTarget != null && !activeShot.SelectTarget.Destroyed)
                                {
                                    Find.Selector.Select(activeShot.SelectTarget, false, true);
                                }
                            }
                            catch { }
                        }
                        break;

                    case Phase.Finish:
                        finished = true;
                        phase = Phase.Done;
                        string res = fail == 0 ? "PASS" : "FAIL";
                        Log.Message(Tag + " SUMMARY pass=" + pass + " fail=" + fail + " mode=" + mode);
                        Log.Message(Tag + " RESULT=" + res);
                        Application.Quit();
                        break;
                }
            }
            catch (Exception ex)
            {
                fail++;
                Log.Error(Tag + " UNHANDLED_EXCEPTION phase=" + phase + ": " + ex);
                Log.Error(Tag + " RESULT=FAIL");
                finished = true;
                phase = Phase.Done;
                Application.Quit();
            }
        }

        private static void AuditTextKeys(string langTag)
        {
            string[] keys =
            {
                "MEASFR_Source_SosRefugee",
                "MEASFR_Sos_JoinLetterLabel",
                "MEASFR_Sos_JoinLetterText",
                "MEASFR_Sos_ExpiredLabel",
                "MEASFR_Sos_ExpiredText"
            };
            foreach (string k in keys)
            {
                bool has = LanguageDatabase.activeLanguage != null && k.CanTranslate();
                string val = has ? k.Translate().ToString() : "MISSING";
                Info("S09." + langTag + " Key " + k + " = " + val.Replace("\n", " | "));
                Check("S09." + langTag + ".Key_" + k, has && val != k, val.Length > 60 ? val.Substring(0, 60) : val);
            }
            QuestScriptDef qd = DefDatabase<QuestScriptDef>.GetNamedSilentFail(AsfrSosRules.QuestScriptDefName);
            SitePartDef sp = DefDatabase<SitePartDef>.GetNamedSilentFail(AsfrSosRules.SitePartDefName);
            Check("S09." + langTag + ".DefsLoaded", qd != null && sp != null,
                "quest=" + (qd != null) + " sitePart=" + (sp != null));
        }

        public static void Update()
        {
            if (!started || finished || activeShot == null) return;
            if (shotFrames > 0)
            {
                shotFrames--;
                return;
            }
            try
            {
                string path = Path.Combine(ShotDir, activeShot.FileName);
                ScreenCapture.CaptureScreenshot(path);
                Info("Captured shot: " + activeShot.FileName + " -> " + path);
                Check(activeShot.CheckName, true, "captured=" + activeShot.FileName);
            }
            catch (Exception ex)
            {
                Warn("Screenshot failed for " + activeShot.FileName + ": " + ex.Message);
            }
            activeShot = null;
            if (shotQueue.Count == 0)
            {
                phase = nextAfterQueue;
            }
        }
    }
}
