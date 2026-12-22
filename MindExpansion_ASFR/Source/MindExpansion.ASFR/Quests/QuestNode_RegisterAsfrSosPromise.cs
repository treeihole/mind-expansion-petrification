using System;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Runs once in the independent quest tree immediately after vanilla
    /// Util_GenerateSite has used the vanilla DownedRefugee worker to generate the
    /// original Pawn. Records identifiers only; does not own, move, damage or alter
    /// the Pawn or the site.
    /// </summary>
    public class QuestNode_RegisterAsfrSosPromise : QuestNode
    {
        protected override bool TestRunInt(Slate slate)
        {
            return true;
        }

        protected override void RunInt()
        {
            try
            {
                Slate slate = QuestGen.slate;
                Quest quest = QuestGen.quest;
                WorldComponent_AsfrSosPromise promises = WorldComponent_AsfrSosPromise.Current;
                Pawn refugee = slate != null ? slate.Get<Pawn>("refugee", null, false) : null;
                Site site = slate != null ? slate.Get<Site>("site", null, false) : null;
                int tile = site != null && site.Tile.Valid ? site.Tile.tileId : -1;

                if (quest == null || refugee == null || promises == null)
                {
                    Log.Error(AsfrSosRules.LogPrefix + "registration skipped: quest="
                        + (quest != null ? quest.id.ToString() : "null")
                        + " pawn=" + (refugee != null ? refugee.thingIDNumber.ToString() : "null")
                        + " worldComponent=" + (promises != null ? "present" : "missing"));
                    return;
                }

                promises.RegisterForQuest(refugee, quest.id, tile);
            }
            catch (Exception ex)
            {
                Log.Error(AsfrSosRules.LogPrefix + "registration threw: "
                    + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}
