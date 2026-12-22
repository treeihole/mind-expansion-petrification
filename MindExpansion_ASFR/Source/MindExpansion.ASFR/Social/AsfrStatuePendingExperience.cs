using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Independent category of a real interaction that happened while a Pawn was materialized
    /// as a living statue. Kept separate from the 24-entry display ObjectiveHistory.
    /// </summary>
    public enum AsfrStatueInteractionKind
    {
        Touch = 0,
        Wipe = 1,
        Admire = 2,
        PublicDisplay = 3,
        /// <summary>B2-1: a real completed carry episode (picked up - carried - put down).</summary>
        Carry = 4,
        /// <summary>B2-2: a real completed spoken notice heard by the sealed person.</summary>
        Whisper = 5
    }

    /// <summary>How much the sealed person herself knows about an actor. Missing/old data is Unknown.</summary>
    public enum AsfrKnowledgeState
    {
        Unknown = 0,
        Anonymous = 1,
        Recognized = 2
    }

    /// <summary>Three-valued evidence. Unknown is deliberately not the same as "no".</summary>
    public enum AsfrEvidenceState
    {
        Unknown = 0,
        No = 1,
        Yes = 2
    }

    /// <summary>
    /// Three separate publicness facts are stored per perceived contact:
    /// location risk lives on the bucket, actual third-party witnessing on witness fields,
    /// and what the subject knew/when on this enum. She may perceive a contact without
    /// knowing that anyone else saw it, or learn about exposure later.
    /// </summary>
    public enum AsfrExposureKnowledge
    {
        Unknown = 0,
        Unaware = 1,
        PerceivedAtTime = 2,
        LearnedLater = 3
    }

    /// <summary>
    /// B2-2 voice evidence. HeardOnly means the sealed person noticed a voice but cannot tell
    /// whose it was; RecognizedVoice is only set from an explicit pre-event familiarity fact.
    /// </summary>
    public enum AsfrVoiceEvidence
    {
        None = 0,
        HeardOnly = 1,
        RecognizedVoice = 2
    }

    /// <summary>
    /// B2-1 coarse subjective time category. Objective ticks are kept only for ordering,
    /// merging, saving and objective history; the player-facing text never reports a number.
    /// </summary>
    public enum AsfrSubjectiveTimeFeel
    {
        Unspecified = 0,
        Fragment = 1,
        Brief = 2,
        Intermittent = 3,
        Lingering = 4
    }

    /// <summary>
    /// Explicit evidence supplied for one completed contact. Gameplay Touch/Wipe uses
    /// <see cref="ForContactInRoom"/> and therefore stays anonymous with Unknown exposure
    /// and witness evidence. Recognized/witness/exposure values are only evidence for a
    /// caller that actually has such a fact (B1-2 tests construct that input explicitly);
    /// internal ThingIDs alone never grant recognition.
    /// </summary>
    public sealed class AsfrPendingContactEvidence
    {
        public AsfrKnowledgeState actorKnowledge = AsfrKnowledgeState.Unknown;
        public string recognitionBasis = string.Empty;

        public AsfrEvidenceState locationRisk = AsfrEvidenceState.Unknown;
        public string locationRoleDefName = string.Empty;
        public string locationKey = string.Empty;

        public AsfrEvidenceState actualThirdPartyWitness = AsfrEvidenceState.Unknown;
        public int witnessThingId = -1;
        public string witnessNameSnapshot = string.Empty;
        public AsfrKnowledgeState witnessKnowledge = AsfrKnowledgeState.Unknown;

        public AsfrExposureKnowledge exposureKnowledge = AsfrExposureKnowledge.Unknown;
        public int exposureLearnedTick = -1;

        // B2 evidence. Missing/old data stays Unknown/None.
        public AsfrVoiceEvidence voiceEvidence = AsfrVoiceEvidence.None;
        public AsfrSubjectiveTimeFeel subjectiveTimeFeel = AsfrSubjectiveTimeFeel.Unspecified;
        public AsfrEvidenceState subjectMaterialKnowledge = AsfrEvidenceState.Unknown;

        /// <summary>Evidence supplied by a real completed touch/wipe with no recognition channel.</summary>
        public static AsfrPendingContactEvidence ForContactInRoom(Room room)
        {
            AsfrPendingContactEvidence evidence = new AsfrPendingContactEvidence
            {
                actorKnowledge = AsfrKnowledgeState.Anonymous,
                recognitionBasis = "direct_tactile_contact_without_recognition"
            };

            if (room == null)
            {
                return evidence;
            }

            try
            {
                if (Comp_AsfrSocialExperience.IsQuietPrivateRoom(room))
                {
                    evidence.locationRisk = AsfrEvidenceState.No;
                }
                else if (Comp_AsfrSocialExperience.IsPublicRoom(room))
                {
                    evidence.locationRisk = AsfrEvidenceState.Yes;
                }
                else
                {
                    // Workshops, outdoors, doorways and unrecognised room roles are not
                    // evidence of a public risk; do not turn "not a known private room" into Yes.
                    evidence.locationRisk = AsfrEvidenceState.Unknown;
                }

                evidence.locationRoleDefName = room.Role != null ? (room.Role.defName ?? string.Empty) : string.Empty;
                int mapId = room.Map != null ? room.Map.uniqueID : -1;
                int roomId = -1;
                try
                {
                    roomId = room.ID;
                }
                catch
                {
                    roomId = -1;
                }

                evidence.locationKey = "room:" + mapId.ToString() + ":" + roomId.ToString();
            }
            catch
            {
                evidence.locationRisk = AsfrEvidenceState.Unknown;
                evidence.locationRoleDefName = string.Empty;
                evidence.locationKey = string.Empty;
            }

            return evidence;
        }

        /// <summary>Compatibility adapter for the old boolean callers. New gameplay stops using it.</summary>
        public static AsfrPendingContactEvidence ForLegacyBoolean(bool isPublicLocation, string locationLabel)
        {
            return new AsfrPendingContactEvidence
            {
                actorKnowledge = AsfrKnowledgeState.Anonymous,
                recognitionBasis = "legacy_boolean_contact",
                locationRisk = isPublicLocation ? AsfrEvidenceState.Yes : AsfrEvidenceState.No,
                locationRoleDefName = string.Empty,
                locationKey = "label:" + (locationLabel ?? string.Empty)
            };
        }

        /// <summary>Explicit recognized contact supplied by an authorized recognition channel/test fixture.</summary>
        public static AsfrPendingContactEvidence ForRecognizedContact(
            string recognitionBasis,
            AsfrEvidenceState locationRisk = AsfrEvidenceState.Unknown,
            string locationRoleDefName = "",
            string locationKey = "")
        {
            return new AsfrPendingContactEvidence
            {
                actorKnowledge = AsfrKnowledgeState.Recognized,
                recognitionBasis = recognitionBasis ?? string.Empty,
                locationRisk = locationRisk,
                locationRoleDefName = locationRoleDefName ?? string.Empty,
                locationKey = locationKey ?? string.Empty
            };
        }

        /// <summary>B2-2: a completed spoken notice. Nothing about a room or a witness is implied.</summary>
        public static AsfrPendingContactEvidence ForVoice(
            bool recognizedVoice,
            string recognitionBasis)
        {
            return new AsfrPendingContactEvidence
            {
                actorKnowledge = recognizedVoice ? AsfrKnowledgeState.Recognized : AsfrKnowledgeState.Anonymous,
                recognitionBasis = recognizedVoice ? (recognitionBasis ?? string.Empty) : string.Empty,
                voiceEvidence = recognizedVoice ? AsfrVoiceEvidence.RecognizedVoice : AsfrVoiceEvidence.HeardOnly,
                locationRisk = AsfrEvidenceState.Unknown
            };
        }

        /// <summary>
        /// B2-1: a completed carry episode. Carrier recognition is only ever supplied when a
        /// same-actor valid notice was bound to this actual pickup; otherwise it is anonymous.
        /// </summary>
        public static AsfrPendingContactEvidence ForCarry(
            bool recognizedCarrier,
            string recognitionBasis,
            AsfrSubjectiveTimeFeel feel)
        {
            return new AsfrPendingContactEvidence
            {
                actorKnowledge = recognizedCarrier ? AsfrKnowledgeState.Recognized : AsfrKnowledgeState.Anonymous,
                recognitionBasis = recognizedCarrier ? (recognitionBasis ?? string.Empty) : string.Empty,
                subjectiveTimeFeel = feel,
                locationRisk = AsfrEvidenceState.Unknown
            };
        }

        /// <summary>
        /// A witness must be a third party: neither the person who acted nor the sealed
        /// subject herself. An invalid witness is discarded as Unknown, never relabelled.
        /// </summary>
        public AsfrPendingContactEvidence ForParticipants(int actorThingId, int subjectThingId)
        {
            if (actualThirdPartyWitness != AsfrEvidenceState.Yes
                || (witnessThingId != actorThingId && witnessThingId != subjectThingId))
                return this;

            return new AsfrPendingContactEvidence
            {
                actorKnowledge = actorKnowledge,
                recognitionBasis = recognitionBasis,
                locationRisk = locationRisk,
                locationRoleDefName = locationRoleDefName,
                locationKey = locationKey,
                actualThirdPartyWitness = AsfrEvidenceState.Unknown,
                witnessThingId = -1,
                witnessNameSnapshot = string.Empty,
                witnessKnowledge = AsfrKnowledgeState.Unknown,
                exposureKnowledge = exposureKnowledge,
                exposureLearnedTick = exposureLearnedTick,
                voiceEvidence = voiceEvidence,
                subjectiveTimeFeel = subjectiveTimeFeel,
                subjectMaterialKnowledge = subjectMaterialKnowledge
            };
        }
    }

    /// <summary>
    /// One bounded perceived-contact record. It stores objective identity only as an inert
    /// carrier; actorKnowledge/witnessKnowledge controls whether the sealed person can name
    /// anyone. Old or missing evidence fields load as Unknown.
    /// </summary>
    public sealed class AsfrStatuePendingActorBucket : IExposable
    {
        public AsfrStatueInteractionKind kind = AsfrStatueInteractionKind.Touch;
        public int actorThingId = -1;
        public string actorNameSnapshot = string.Empty;
        public string locationLabel = string.Empty;
        public int count;
        public int firstTick;
        public int lastTick;
        // Legacy summary field. New subjective settlement uses locationRisk/exposureKnowledge.
        public bool isPublicLocation;
        public float intensity;
        public int mergedInWindow;

        // B1-2 perception evidence. Unknown is the load/missing default.
        public AsfrKnowledgeState actorKnowledge = AsfrKnowledgeState.Unknown;
        public string recognitionBasis = string.Empty;
        public AsfrEvidenceState locationRisk = AsfrEvidenceState.Unknown;
        public string locationRoleDefName = string.Empty;
        public string locationKey = string.Empty;
        public AsfrEvidenceState actualThirdPartyWitness = AsfrEvidenceState.Unknown;
        public int witnessThingId = -1;
        public string witnessNameSnapshot = string.Empty;
        public AsfrKnowledgeState witnessKnowledge = AsfrKnowledgeState.Unknown;
        public AsfrExposureKnowledge exposureKnowledge = AsfrExposureKnowledge.Unknown;
        public int exposureLearnedTick = -1;

        // B2 evidence. Missing/old data stays None/Unspecified/Unknown.
        public AsfrVoiceEvidence voiceEvidence = AsfrVoiceEvidence.None;
        public int subjectiveTimeFeel = (int)AsfrSubjectiveTimeFeel.Unspecified;
        public AsfrEvidenceState subjectMaterialKnowledge = AsfrEvidenceState.Unknown;

        public void ExposeData()
        {
            Scribe_Values.Look(ref kind, "kind", AsfrStatueInteractionKind.Touch);
            Scribe_Values.Look(ref actorThingId, "actorThingId", -1);
            Scribe_Values.Look(ref actorNameSnapshot, "actorNameSnapshot", string.Empty);
            Scribe_Values.Look(ref locationLabel, "locationLabel", string.Empty);
            Scribe_Values.Look(ref count, "count", 0);
            Scribe_Values.Look(ref firstTick, "firstTick", 0);
            Scribe_Values.Look(ref lastTick, "lastTick", 0);
            Scribe_Values.Look(ref isPublicLocation, "isPublicLocation", false);
            Scribe_Values.Look(ref intensity, "intensity", 0f);
            Scribe_Values.Look(ref mergedInWindow, "mergedInWindow", 0);

            Scribe_Values.Look(ref actorKnowledge, "actorKnowledge", AsfrKnowledgeState.Unknown);
            Scribe_Values.Look(ref recognitionBasis, "recognitionBasis", string.Empty);
            Scribe_Values.Look(ref locationRisk, "locationRisk", AsfrEvidenceState.Unknown);
            Scribe_Values.Look(ref locationRoleDefName, "locationRoleDefName", string.Empty);
            Scribe_Values.Look(ref locationKey, "locationKey", string.Empty);
            Scribe_Values.Look(ref actualThirdPartyWitness, "actualThirdPartyWitness", AsfrEvidenceState.Unknown);
            Scribe_Values.Look(ref witnessThingId, "witnessThingId", -1);
            Scribe_Values.Look(ref witnessNameSnapshot, "witnessNameSnapshot", string.Empty);
            Scribe_Values.Look(ref witnessKnowledge, "witnessKnowledge", AsfrKnowledgeState.Unknown);
            Scribe_Values.Look(ref exposureKnowledge, "exposureKnowledge", AsfrExposureKnowledge.Unknown);
            Scribe_Values.Look(ref exposureLearnedTick, "exposureLearnedTick", -1);
            Scribe_Values.Look(ref voiceEvidence, "voiceEvidence", AsfrVoiceEvidence.None);
            Scribe_Values.Look(ref subjectiveTimeFeel, "subjectiveTimeFeel", 0);
            Scribe_Values.Look(ref subjectMaterialKnowledge, "subjectMaterialKnowledge", AsfrEvidenceState.Unknown);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                NormalizeAfterLoad();
            }
        }

        private void NormalizeAfterLoad()
        {
            // Data hygiene only. Never infer a name, witness or exposure out of a ThingID.
            if (actorNameSnapshot == null) actorNameSnapshot = string.Empty;
            if (locationLabel == null) locationLabel = string.Empty;
            if (recognitionBasis == null) recognitionBasis = string.Empty;
            if (locationRoleDefName == null) locationRoleDefName = string.Empty;
            if (locationKey == null) locationKey = string.Empty;
            if (witnessNameSnapshot == null) witnessNameSnapshot = string.Empty;
            if (count < 0) count = 0;
            if (mergedInWindow < 0) mergedInWindow = 0;
            if (!MindExpansionRules.IsFinite(intensity) || intensity < 0f) intensity = 0f;

            if (actorKnowledge < AsfrKnowledgeState.Unknown || actorKnowledge > AsfrKnowledgeState.Recognized)
                actorKnowledge = AsfrKnowledgeState.Unknown;
            if (actorKnowledge == AsfrKnowledgeState.Recognized && string.IsNullOrWhiteSpace(recognitionBasis))
                actorKnowledge = AsfrKnowledgeState.Anonymous;
            if (actorKnowledge == AsfrKnowledgeState.Anonymous) recognitionBasis = string.Empty;
            if (locationRisk < AsfrEvidenceState.Unknown || locationRisk > AsfrEvidenceState.Yes)
                locationRisk = AsfrEvidenceState.Unknown;
            if (actualThirdPartyWitness < AsfrEvidenceState.Unknown || actualThirdPartyWitness > AsfrEvidenceState.Yes)
                actualThirdPartyWitness = AsfrEvidenceState.Unknown;
            if (witnessKnowledge < AsfrKnowledgeState.Unknown || witnessKnowledge > AsfrKnowledgeState.Recognized)
                witnessKnowledge = AsfrKnowledgeState.Unknown;
            if (exposureKnowledge < AsfrExposureKnowledge.Unknown
                || exposureKnowledge > AsfrExposureKnowledge.LearnedLater)
                exposureKnowledge = AsfrExposureKnowledge.Unknown;

            if (actualThirdPartyWitness != AsfrEvidenceState.Yes)
            {
                witnessThingId = -1;
                witnessNameSnapshot = string.Empty;
                witnessKnowledge = AsfrKnowledgeState.Unknown;
            }
            else if (witnessThingId < 0 || witnessThingId == actorThingId)
            {
                witnessThingId = -1;
                witnessNameSnapshot = string.Empty;
                witnessKnowledge = AsfrKnowledgeState.Unknown;
            }

            if (witnessKnowledge != AsfrKnowledgeState.Recognized) witnessKnowledge = AsfrKnowledgeState.Unknown;
            if (exposureKnowledge != AsfrExposureKnowledge.LearnedLater) exposureLearnedTick = -1;
            if (voiceEvidence < AsfrVoiceEvidence.None || voiceEvidence > AsfrVoiceEvidence.RecognizedVoice)
                voiceEvidence = AsfrVoiceEvidence.None;
            if (subjectiveTimeFeel < (int)AsfrSubjectiveTimeFeel.Unspecified
                || subjectiveTimeFeel > (int)AsfrSubjectiveTimeFeel.Lingering)
                subjectiveTimeFeel = (int)AsfrSubjectiveTimeFeel.Unspecified;
            if (subjectMaterialKnowledge < AsfrEvidenceState.Unknown
                || subjectMaterialKnowledge > AsfrEvidenceState.Yes)
                subjectMaterialKnowledge = AsfrEvidenceState.Unknown;
            // A RecognizedVoice record must still name a basis; otherwise only "heard".
            if (voiceEvidence == AsfrVoiceEvidence.RecognizedVoice
                && (actorKnowledge != AsfrKnowledgeState.Recognized || string.IsNullOrWhiteSpace(recognitionBasis)))
            {
                voiceEvidence = AsfrVoiceEvidence.HeardOnly;
                actorKnowledge = AsfrKnowledgeState.Anonymous;
                recognitionBasis = string.Empty;
            }
        }
    }

    /// <summary>
    /// Serializable, bounded pending perception ledger that lives on Thing_AsfrLivingStatue.
    /// ObjectiveHistory stays independent. Only completed Touch/Wipe calls enter this ledger;
    /// silent Admire/PublicDisplay and pure room attributes cannot create a subjective event.
    /// The old 24-bucket / 48-event / total-intensity-3 bounds and merge cooldown are retained.
    /// </summary>
    public sealed class AsfrStatuePendingExperienceSummary : IExposable
    {
        public const int MaxBuckets = 24;
        public const int MaxTotalCount = 48;
        public const float MaxTotalIntensity = 3f;
        public const float MaxRawShareIntensity = 64f;
        public const int CurrentPerceptionSchema = 1;

        /// <summary>Same actor + same kind + compatible evidence inside this window may merge.</summary>
        public const int MergeCooldownTicks = 6000;

        public const float TouchBaseIntensity = 0.75f;
        public const float WipeBaseIntensity = 0.55f;
        public const float AdmireBaseIntensity = 0.50f;
        public const float PublicDisplayBaseIntensity = 1.10f;
        // B2 provisional weights. They share the SAME aggregate totals / caps / one settlement.
        public const float CarryBaseIntensity = 0.65f;
        public const float WhisperBaseIntensity = 0.45f;

        public List<AsfrStatuePendingActorBucket> buckets = new List<AsfrStatuePendingActorBucket>();
        public int totalCount;
        public float totalIntensity;
        public int firstTick;
        public int lastTick;
        public int publicCount;

        // 0 = old data without subjective evidence. Such totals are NOT re-settled.
        public int perceptionSchema;
        public int omittedPerceptionFragments;
        public int omittedPerceptionEvents;
        public int perceivedKindMask;
        public int publicExposureEvidenceCount;

        // Raw uncapped share sums of accepted events, bounded only by MaxTotalCount/MaxRawShareIntensity
        // so total intensity clamping (MaxTotalIntensity = 3) preserves true proportions independent of order.
        public float publicExposureIntensity;
        public float privateExposureIntensity;
        public bool legacyShareDowngraded;

        public bool HasSplitShares
        {
            get { return publicExposureIntensity > 0f || privateExposureIntensity > 0f; }
        }

        public float RawPublicExposureIntensity
        {
            get { return publicExposureIntensity; }
        }

        public float RawPrivateExposureIntensity
        {
            get { return privateExposureIntensity; }
        }

        public bool HasAny
        {
            get
            {
                return perceptionSchema >= CurrentPerceptionSchema
                    && totalCount > 0
                    && totalIntensity > 0f;
            }
        }

        public int TotalCount
        {
            get { return totalCount; }
        }

        public float TotalIntensity
        {
            get { return totalIntensity; }
        }

        /// <summary>Legacy risk count. NEVER used as proof of perceived public exposure.</summary>
        public bool HasPublicContext
        {
            get { return publicCount > 0; }
        }

        public bool HasPerceivedContact
        {
            get { return HasAny; }
        }

        public int PerceivedKindMask
        {
            get { return perceivedKindMask; }
        }

        /// <summary>True only when a retained/aggregated record has actual witness AND subject knowledge.</summary>
        public bool HasSubjectivePublicExposure
        {
            get { return HasAny && publicExposureEvidenceCount > 0; }
        }

        public bool HasOmittedDetails
        {
            get { return omittedPerceptionFragments > 0 || omittedPerceptionEvents > 0; }
        }

        public void ExposeData()
        {
            Scribe_Collections.Look(ref buckets, "buckets", LookMode.Deep);
            Scribe_Values.Look(ref totalCount, "totalCount", 0);
            Scribe_Values.Look(ref totalIntensity, "totalIntensity", 0f);
            Scribe_Values.Look(ref firstTick, "firstTick", 0);
            Scribe_Values.Look(ref lastTick, "lastTick", 0);
            Scribe_Values.Look(ref publicCount, "publicCount", 0);

            Scribe_Values.Look(ref perceptionSchema, "perceptionSchema", 0);
            Scribe_Values.Look(ref omittedPerceptionFragments, "omittedPerceptionFragments", 0);
            Scribe_Values.Look(ref omittedPerceptionEvents, "omittedPerceptionEvents", 0);
            Scribe_Values.Look(ref perceivedKindMask, "perceivedKindMask", 0);
            Scribe_Values.Look(ref publicExposureEvidenceCount, "publicExposureEvidenceCount", 0);
            Scribe_Values.Look(ref publicExposureIntensity, "publicExposureIntensity", 0f);
            Scribe_Values.Look(ref privateExposureIntensity, "privateExposureIntensity", 0f);
            Scribe_Values.Look(ref legacyShareDowngraded, "legacyShareDowngraded", false);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                NormalizeAfterLoad();
            }
        }

        private void NormalizeAfterLoad()
        {
            if (buckets == null)
            {
                buckets = new List<AsfrStatuePendingActorBucket>();
            }

            for (int i = buckets.Count - 1; i >= 0; i--)
            {
                if (buckets[i] == null)
                {
                    buckets.RemoveAt(i);
                }
            }

            if (perceptionSchema < 0 || perceptionSchema > CurrentPerceptionSchema)
            {
                // Future/unknown schema is not guessed into subjective facts.
                perceptionSchema = 0;
            }

            if (buckets.Count > MaxBuckets)
            {
                int drop = buckets.Count - MaxBuckets;
                for (int i = 0; i < drop; i++)
                {
                    omittedPerceptionFragments++;
                    omittedPerceptionEvents += buckets[i] != null ? Mathf.Max(0, buckets[i].count) : 0;
                }

                buckets.RemoveRange(0, drop);
            }

            totalCount = Mathf.Clamp(totalCount, 0, MaxTotalCount);
            if (!MindExpansionRules.IsFinite(totalIntensity))
            {
                totalIntensity = 0f;
            }

            totalIntensity = Mathf.Clamp(totalIntensity, 0f, MaxTotalIntensity);
            publicCount = Mathf.Clamp(publicCount, 0, MaxTotalCount);
            if (!MindExpansionRules.IsFinite(firstTick))
            {
                firstTick = 0;
            }

            if (!MindExpansionRules.IsFinite(lastTick))
            {
                lastTick = 0;
            }

            if (omittedPerceptionFragments < 0) omittedPerceptionFragments = 0;
            if (omittedPerceptionEvents < 0) omittedPerceptionEvents = 0;
            perceivedKindMask &= PerceivedKindsMask;
            publicExposureEvidenceCount = Mathf.Clamp(publicExposureEvidenceCount, 0, MaxTotalCount);
            if (!MindExpansionRules.IsFinite(publicExposureIntensity) || publicExposureIntensity < 0f)
                publicExposureIntensity = 0f;
            if (!MindExpansionRules.IsFinite(privateExposureIntensity) || privateExposureIntensity < 0f)
                privateExposureIntensity = 0f;
            publicExposureIntensity = Mathf.Clamp(publicExposureIntensity, 0f, MaxRawShareIntensity);
            privateExposureIntensity = Mathf.Clamp(privateExposureIntensity, 0f, MaxRawShareIntensity);

            // Legacy pending without persisted shares: reconstruct once only when unambiguous;
            // otherwise assign only if evidence is 100% private or 100% public, or mark downgraded
            // without inferring public exposure.
            if (perceptionSchema >= CurrentPerceptionSchema
                && totalCount > 0
                && totalIntensity > 0f
                && !HasSplitShares
                && !legacyShareDowngraded)
            {
                if (omittedPerceptionFragments == 0
                    && omittedPerceptionEvents == 0
                    && buckets != null
                    && buckets.Count > 0)
                {
                    int sumCount = 0;
                    int sumPubCount = 0;
                    float reconPub = 0f;
                    float reconPriv = 0f;
                    for (int i = 0; i < buckets.Count; i++)
                    {
                        AsfrStatuePendingActorBucket b = buckets[i];
                        if (b == null || b.count <= 0 || !MindExpansionRules.IsFinite(b.intensity) || b.intensity <= 0f)
                        {
                            continue;
                        }

                        sumCount += b.count;
                        bool bucketPub = (b.kind == AsfrStatueInteractionKind.Touch || b.kind == AsfrStatueInteractionKind.Wipe)
                            && b.actualThirdPartyWitness == AsfrEvidenceState.Yes
                            && (b.exposureKnowledge == AsfrExposureKnowledge.PerceivedAtTime
                                || b.exposureKnowledge == AsfrExposureKnowledge.LearnedLater);
                        if (bucketPub)
                        {
                            sumPubCount += b.count;
                            reconPub += b.intensity;
                        }
                        else
                        {
                            reconPriv += b.intensity;
                        }
                    }

                    if (sumCount == totalCount
                        && sumPubCount == publicExposureEvidenceCount
                        && (reconPub + reconPriv) > 0f)
                    {
                        publicExposureIntensity = Mathf.Clamp(reconPub, 0f, MaxRawShareIntensity);
                        privateExposureIntensity = Mathf.Clamp(reconPriv, 0f, MaxRawShareIntensity);
                    }
                }

                if (!HasSplitShares)
                {
                    if (publicExposureEvidenceCount <= 0)
                    {
                        publicExposureIntensity = 0f;
                        privateExposureIntensity = Mathf.Clamp(totalIntensity, 0f, MaxRawShareIntensity);
                    }
                    else if (publicExposureEvidenceCount >= totalCount)
                    {
                        publicExposureIntensity = Mathf.Clamp(totalIntensity, 0f, MaxRawShareIntensity);
                        privateExposureIntensity = 0f;
                    }
                    else
                    {
                        legacyShareDowngraded = true;
                    }
                }
            }
        }

        /// <summary>Kinds that may create a subjective fragment in B2.</summary>
        public const int PerceivedKindsMask =
            (1 << (int)AsfrStatueInteractionKind.Touch)
            | (1 << (int)AsfrStatueInteractionKind.Wipe)
            | (1 << (int)AsfrStatueInteractionKind.Carry)
            | (1 << (int)AsfrStatueInteractionKind.Whisper);

        public static float BaseIntensity(AsfrStatueInteractionKind kind)
        {
            switch (kind)
            {
                case AsfrStatueInteractionKind.Wipe:
                    return WipeBaseIntensity;
                case AsfrStatueInteractionKind.Admire:
                    return AdmireBaseIntensity;
                case AsfrStatueInteractionKind.PublicDisplay:
                    return PublicDisplayBaseIntensity;
                case AsfrStatueInteractionKind.Carry:
                    return CarryBaseIntensity;
                case AsfrStatueInteractionKind.Whisper:
                    return WhisperBaseIntensity;
                default:
                    return TouchBaseIntensity;
            }
        }

        /// <summary>
        /// Finds a retained bucket by original action kind + inert actor ID. This does not
        /// grant recognition; use GetPrimaryRecognizedContactBucket for attribution.
        /// </summary>
        public AsfrStatuePendingActorBucket FindBucket(AsfrStatueInteractionKind kind, int actorThingId)
        {
            if (buckets == null)
            {
                return null;
            }

            for (int i = 0; i < buckets.Count; i++)
            {
                AsfrStatuePendingActorBucket b = buckets[i];
                if (b != null && b.kind == kind && b.actorThingId == actorThingId)
                {
                    return b;
                }
            }

            return null;
        }

        /// <summary>Compatibility overload: completed real Touch/Wipe, anonymous by default.</summary>
        public bool Record(
            AsfrStatueInteractionKind kind,
            int actorThingId,
            string actorNameSnapshot,
            bool isPublicLocation,
            string locationLabel,
            int now)
        {
            return Record(
                kind,
                actorThingId,
                actorNameSnapshot,
                locationLabel,
                AsfrPendingContactEvidence.ForLegacyBoolean(isPublicLocation, locationLabel),
                now);
        }

        /// <summary>
        /// Records one real completed Touch/Wipe perception. Admire/PublicDisplay and any
        /// room-only "fact" return false without touching totals or slots. Returns false
        /// when the overall bounded event cap is reached.
        /// </summary>
        public bool Record(
            AsfrStatueInteractionKind kind,
            int actorThingId,
            string actorNameSnapshot,
            string locationLabel,
            AsfrPendingContactEvidence evidence,
            int now)
        {
            if (actorThingId < 0)
            {
                return false;
            }

            // Silent looking or mere presence is not a subjective contact experience.
            // B2 adds two real completed events: an actual carry episode and a spoken notice.
            if (!IsSubjectiveKind(kind))
            {
                return false;
            }

            if (perceptionSchema < CurrentPerceptionSchema)
            {
                // Legacy (schema 0) totals may contain silent Admire/PublicDisplay
                // history that was never subjective evidence. Discard that subjective
                // ledger on upgrade so one new contact cannot retroactively settle
                // it, consume the perceived-event cap, or name anyone from it.
                // ObjectiveHistory lives outside this summary and is untouched.
                buckets = new List<AsfrStatuePendingActorBucket>();
                totalCount = 0;
                totalIntensity = 0f;
                firstTick = 0;
                lastTick = 0;
                publicCount = 0;
                omittedPerceptionFragments = 0;
                omittedPerceptionEvents = 0;
                perceivedKindMask = 0;
                publicExposureEvidenceCount = 0;
                publicExposureIntensity = 0f;
                privateExposureIntensity = 0f;
                perceptionSchema = CurrentPerceptionSchema;
            }

            if (buckets == null)
            {
                buckets = new List<AsfrStatuePendingActorBucket>();
            }

            // Overall perceived-event cap. Only completed contacts reach this point, so
            // silent Admire/PublicDisplay can never consume the subjective slots.
            if (totalCount >= MaxTotalCount)
            {
                omittedPerceptionEvents++;
                return false;
            }

            if (!MindExpansionRules.IsFinite(totalIntensity))
            {
                totalIntensity = 0f;
            }

            AsfrPendingContactEvidence normalized = NormalizeEvidence(evidence, now, actorThingId);
            if (kind == AsfrStatueInteractionKind.Carry || kind == AsfrStatueInteractionKind.Whisper)
            {
                // Voice and carrying never carry public exposure or a third-party witness.
                normalized.locationRisk = AsfrEvidenceState.Unknown;
                normalized.locationRoleDefName = string.Empty;
                normalized.locationKey = string.Empty;
                normalized.actualThirdPartyWitness = AsfrEvidenceState.Unknown;
                normalized.witnessThingId = -1;
                normalized.witnessNameSnapshot = string.Empty;
                normalized.witnessKnowledge = AsfrKnowledgeState.Unknown;
                normalized.exposureKnowledge = AsfrExposureKnowledge.Unknown;
                normalized.exposureLearnedTick = -1;
            }

            if (kind == AsfrStatueInteractionKind.Whisper)
            {
                bool recognizedVoice = normalized.actorKnowledge == AsfrKnowledgeState.Recognized;
                normalized.voiceEvidence = recognizedVoice
                    ? AsfrVoiceEvidence.RecognizedVoice
                    : (normalized.voiceEvidence == AsfrVoiceEvidence.None
                        ? AsfrVoiceEvidence.HeardOnly
                        : normalized.voiceEvidence);
                if (!recognizedVoice) normalized.voiceEvidence = AsfrVoiceEvidence.HeardOnly;
            }
            else if (kind == AsfrStatueInteractionKind.Carry)
            {
                normalized.voiceEvidence = AsfrVoiceEvidence.None;
            }

            AsfrStatuePendingActorBucket last = buckets.Count > 0 ? buckets[buckets.Count - 1] : null;

            // Adjacency + evidence compatibility: only the immediately preceding retained
            // event can merge. No cross-location, cross-identity-basis or anonymous-to-
            // recognized backfill is allowed.
            bool merge = IsAdjacentAndCompatible(
                last,
                kind,
                actorThingId,
                locationLabel,
                normalized,
                now);

            int exponent = merge ? last.mergedInWindow : 0;
            if (exponent < 0) exponent = 0;
            if (exponent > 16) exponent = 16;

            float add = BaseIntensity(kind) * Mathf.Pow(0.5f, exponent);
            AsfrStatuePendingActorBucket bucket;
            if (merge)
            {
                bucket = last;
                bucket.count++;
                bucket.lastTick = now;
                if (!string.IsNullOrEmpty(locationLabel)) bucket.locationLabel = locationLabel;
                if (normalized.actorKnowledge == AsfrKnowledgeState.Recognized)
                {
                    bucket.actorNameSnapshot = actorNameSnapshot ?? string.Empty;
                }

                bucket.intensity += add;
                bucket.mergedInWindow = exponent + 1;
            }
            else
            {
                if (buckets.Count >= MaxBuckets)
                {
                    // Bounded details: drop the oldest fragment but keep already-counted
                    // aggregate totals/intensity and leave an auditable omission marker.
                    AsfrStatuePendingActorBucket oldest = buckets[0];
                    omittedPerceptionFragments++;
                    omittedPerceptionEvents += oldest != null ? Mathf.Max(0, oldest.count) : 0;
                    buckets.RemoveAt(0);
                }

                bucket = new AsfrStatuePendingActorBucket
                {
                    kind = kind,
                    actorThingId = actorThingId,
                    actorNameSnapshot = actorNameSnapshot ?? string.Empty,
                    locationLabel = locationLabel ?? string.Empty,
                    count = 1,
                    firstTick = now,
                    lastTick = now,
                    isPublicLocation = normalized.locationRisk == AsfrEvidenceState.Yes,
                    intensity = add,
                    mergedInWindow = 1,
                    actorKnowledge = normalized.actorKnowledge,
                    recognitionBasis = normalized.recognitionBasis ?? string.Empty,
                    locationRisk = normalized.locationRisk,
                    locationRoleDefName = normalized.locationRoleDefName ?? string.Empty,
                    locationKey = normalized.locationKey ?? string.Empty,
                    actualThirdPartyWitness = normalized.actualThirdPartyWitness,
                    witnessThingId = normalized.witnessThingId,
                    witnessNameSnapshot = normalized.witnessNameSnapshot ?? string.Empty,
                    witnessKnowledge = normalized.witnessKnowledge,
                    exposureKnowledge = normalized.exposureKnowledge,
                    exposureLearnedTick = normalized.exposureLearnedTick,
                    voiceEvidence = normalized.voiceEvidence,
                    subjectiveTimeFeel = (int)normalized.subjectiveTimeFeel,
                    subjectMaterialKnowledge = normalized.subjectMaterialKnowledge
                };
                buckets.Add(bucket);
            }

            totalCount++;
            totalIntensity = Mathf.Min(MaxTotalIntensity, totalIntensity + add);
            if (totalCount == 1)
            {
                firstTick = now;
            }

            lastTick = now;
            perceivedKindMask |= 1 << (int)kind;
            if (normalized.locationRisk == AsfrEvidenceState.Yes)
            {
                publicCount++;
            }

            bool actualPublicShare = (kind == AsfrStatueInteractionKind.Touch
                    || kind == AsfrStatueInteractionKind.Wipe)
                && IsActualPublicExposure(normalized);
            if (actualPublicShare)
            {
                publicExposureEvidenceCount++;
                publicExposureIntensity = Mathf.Min(MaxRawShareIntensity, publicExposureIntensity + add);
            }
            else
            {
                privateExposureIntensity = Mathf.Min(MaxRawShareIntensity, privateExposureIntensity + add);
            }
            legacyShareDowngraded = false;

            return true;
        }

        public static bool IsSubjectiveKind(AsfrStatueInteractionKind kind)
        {
            return kind == AsfrStatueInteractionKind.Touch
                || kind == AsfrStatueInteractionKind.Wipe
                || kind == AsfrStatueInteractionKind.Carry
                || kind == AsfrStatueInteractionKind.Whisper;
        }

        private static AsfrPendingContactEvidence NormalizeEvidence(
            AsfrPendingContactEvidence evidence,
            int now,
            int actorThingId)
        {
            AsfrPendingContactEvidence n = new AsfrPendingContactEvidence();
            if (evidence == null)
            {
                n.actorKnowledge = AsfrKnowledgeState.Anonymous;
                n.recognitionBasis = "unspecified_direct_contact";
                return n;
            }

            n.recognitionBasis = evidence.recognitionBasis ?? string.Empty;
            n.actorKnowledge = evidence.actorKnowledge == AsfrKnowledgeState.Recognized
                && !string.IsNullOrWhiteSpace(n.recognitionBasis)
                    ? AsfrKnowledgeState.Recognized
                    : AsfrKnowledgeState.Anonymous;
            if (n.actorKnowledge == AsfrKnowledgeState.Anonymous) n.recognitionBasis = string.Empty;

            n.locationRisk = InRange(evidence.locationRisk) ? evidence.locationRisk : AsfrEvidenceState.Unknown;
            n.locationRoleDefName = evidence.locationRoleDefName ?? string.Empty;
            n.locationKey = evidence.locationKey ?? string.Empty;

            n.actualThirdPartyWitness = InRange(evidence.actualThirdPartyWitness)
                ? evidence.actualThirdPartyWitness
                : AsfrEvidenceState.Unknown;
            n.witnessThingId = evidence.witnessThingId;
            n.witnessNameSnapshot = evidence.witnessNameSnapshot ?? string.Empty;
            n.witnessKnowledge = evidence.witnessKnowledge == AsfrKnowledgeState.Recognized
                    ? AsfrKnowledgeState.Recognized
                    : AsfrKnowledgeState.Unknown;
            if (n.actualThirdPartyWitness == AsfrEvidenceState.Yes
                && n.witnessThingId == actorThingId)
            {
                // The toucher is not a third-party witness.
                n.actualThirdPartyWitness = AsfrEvidenceState.Unknown;
            }

            if (n.actualThirdPartyWitness != AsfrEvidenceState.Yes || n.witnessThingId < 0)
            {
                n.witnessThingId = -1;
                n.witnessNameSnapshot = string.Empty;
                n.witnessKnowledge = AsfrKnowledgeState.Unknown;
            }

            n.exposureKnowledge = evidence.exposureKnowledge >= AsfrExposureKnowledge.Unknown
                    && evidence.exposureKnowledge <= AsfrExposureKnowledge.LearnedLater
                ? evidence.exposureKnowledge
                : AsfrExposureKnowledge.Unknown;
            n.exposureLearnedTick = evidence.exposureLearnedTick;
            if (n.exposureKnowledge == AsfrExposureKnowledge.LearnedLater && n.exposureLearnedTick < 0)
            {
                n.exposureLearnedTick = now;
            }

            if (n.exposureKnowledge != AsfrExposureKnowledge.LearnedLater) n.exposureLearnedTick = -1;

            n.voiceEvidence = evidence.voiceEvidence >= AsfrVoiceEvidence.None
                    && evidence.voiceEvidence <= AsfrVoiceEvidence.RecognizedVoice
                ? evidence.voiceEvidence
                : AsfrVoiceEvidence.None;
            n.subjectiveTimeFeel = evidence.subjectiveTimeFeel >= AsfrSubjectiveTimeFeel.Unspecified
                    && evidence.subjectiveTimeFeel <= AsfrSubjectiveTimeFeel.Lingering
                ? evidence.subjectiveTimeFeel
                : AsfrSubjectiveTimeFeel.Unspecified;
            n.subjectMaterialKnowledge = InRange(evidence.subjectMaterialKnowledge)
                ? evidence.subjectMaterialKnowledge
                : AsfrEvidenceState.Unknown;
            return n;
        }

        private static bool InRange(AsfrEvidenceState state)
        {
            return state >= AsfrEvidenceState.Unknown && state <= AsfrEvidenceState.Yes;
        }

        private static bool IsActualPublicExposure(AsfrPendingContactEvidence evidence)
        {
            return evidence.actualThirdPartyWitness == AsfrEvidenceState.Yes
                && (evidence.exposureKnowledge == AsfrExposureKnowledge.PerceivedAtTime
                    || evidence.exposureKnowledge == AsfrExposureKnowledge.LearnedLater);
        }

        private static bool IsAdjacentAndCompatible(
            AsfrStatuePendingActorBucket bucket,
            AsfrStatueInteractionKind kind,
            int actorThingId,
            string locationLabel,
            AsfrPendingContactEvidence evidence,
            int now)
        {
            if (bucket == null) return false;
            if (bucket.kind != kind || bucket.actorThingId != actorThingId) return false;
            // B2 carry episodes and spoken notices are kept as their own ordered fragments.
            // Merging them would blur subjective-time categories and heard/recognized voice
            // evidence; bounded slots + omission counters still apply.
            if (kind == AsfrStatueInteractionKind.Carry || kind == AsfrStatueInteractionKind.Whisper)
                return false;
            if (now - bucket.lastTick < 0 || now - bucket.lastTick >= MergeCooldownTicks) return false;
            if (bucket.actorKnowledge != evidence.actorKnowledge) return false;
            if (evidence.actorKnowledge == AsfrKnowledgeState.Recognized
                && !string.Equals(bucket.recognitionBasis ?? string.Empty, evidence.recognitionBasis ?? string.Empty, StringComparison.Ordinal))
                return false;
            if (bucket.locationRisk != evidence.locationRisk) return false;
            if (!string.Equals(bucket.locationRoleDefName ?? string.Empty, evidence.locationRoleDefName ?? string.Empty, StringComparison.Ordinal))
                return false;
            if (!string.Equals(bucket.locationKey ?? string.Empty, evidence.locationKey ?? string.Empty, StringComparison.Ordinal))
                return false;
            string bucketLabel = bucket.locationLabel ?? string.Empty;
            string incomingLabel = locationLabel ?? string.Empty;
            if (string.IsNullOrEmpty(bucket.locationKey)
                && !string.Equals(bucketLabel, incomingLabel, StringComparison.Ordinal))
                return false;

            if (bucket.actualThirdPartyWitness != evidence.actualThirdPartyWitness) return false;
            if (evidence.actualThirdPartyWitness == AsfrEvidenceState.Yes)
            {
                if (bucket.witnessThingId != evidence.witnessThingId) return false;
                if (!string.Equals(bucket.witnessNameSnapshot ?? string.Empty, evidence.witnessNameSnapshot ?? string.Empty, StringComparison.Ordinal))
                    return false;
                if (bucket.witnessKnowledge != evidence.witnessKnowledge) return false;
            }

            if (bucket.exposureKnowledge != evidence.exposureKnowledge) return false;
            if (evidence.exposureKnowledge == AsfrExposureKnowledge.LearnedLater
                && bucket.exposureLearnedTick != evidence.exposureLearnedTick)
                return false;

            return true;
        }

        /// <summary>
        /// Combined intensity handed to the single Core settlement (bounded 0.25..3 by Core too).
        /// Totals are one aggregate view of the same completed events as the bounded buckets.
        /// </summary>
        public float GetSettlementIntensity()
        {
            if (!HasAny)
            {
                return 0f;
            }

            return Mathf.Clamp(totalIntensity, 0.25f, MaxTotalIntensity);
        }

        /// <summary>
        /// Share of the single capped settlement intensity backed by verified same-event
        /// public exposure. Preserves raw uncapped ratio when capped once at MaxTotalIntensity.
        /// Downgraded unknown legacy pending records never infer public exposure.
        /// </summary>
        public float GetPublicExposureShareIntensity()
        {
            if (!HasAny)
            {
                return 0f;
            }

            float sum = publicExposureIntensity + privateExposureIntensity;
            if (sum <= 0f)
            {
                if (legacyShareDowngraded)
                {
                    return 0f;
                }

                return HasSubjectivePublicExposure ? GetSettlementIntensity() : 0f;
            }

            float total = Mathf.Clamp(sum, 0.25f, MaxTotalIntensity);
            return total * (Mathf.Clamp(publicExposureIntensity, 0f, sum) / sum);
        }

        public float GetPrivateExposureShareIntensity()
        {
            if (!HasAny)
            {
                return 0f;
            }

            float sum = publicExposureIntensity + privateExposureIntensity;
            if (sum <= 0f)
            {
                if (legacyShareDowngraded)
                {
                    return GetSettlementIntensity();
                }

                return HasSubjectivePublicExposure ? 0f : GetSettlementIntensity();
            }

            float total = Mathf.Clamp(sum, 0.25f, MaxTotalIntensity);
            return total * (Mathf.Clamp(privateExposureIntensity, 0f, sum) / sum);
        }

        /// <summary>
        /// True when the same single request contains both a genuinely public contribution
        /// and a private contribution. The frozen B1-2 Core contract has one kind + one
        /// intensity and cannot apply two different public/private bases losslessly.
        /// </summary>
        public bool HasMixedPublicPrivateExposure
        {
            get
            {
                return HasAny
                    && GetPublicExposureShareIntensity() > 0.0001f
                    && GetPrivateExposureShareIntensity() > 0.0001f;
            }
        }

        /// <summary>Legacy observation helper: highest-count bucket regardless of knowledge.</summary>
        public AsfrStatuePendingActorBucket GetPrimaryActorBucket()
        {
            return GetPrimaryBucket(false);
        }

        /// <summary>
        /// The only bucket allowed to create a named contact impression. ThingIDs alone
        /// never qualify: actorKnowledge must be Recognized from explicit evidence.
        /// </summary>
        public AsfrStatuePendingActorBucket GetPrimaryRecognizedContactBucket()
        {
            return GetPrimaryBucket(true);
        }

        private AsfrStatuePendingActorBucket GetPrimaryBucket(bool recognizedOnly)
        {
            if (buckets == null || buckets.Count == 0)
            {
                return null;
            }

            AsfrStatuePendingActorBucket best = null;
            bool bestIsDirect = false;
            for (int i = 0; i < buckets.Count; i++)
            {
                AsfrStatuePendingActorBucket b = buckets[i];
                if (b == null || b.actorThingId < 0) continue;
                if (b.kind != AsfrStatueInteractionKind.Touch && b.kind != AsfrStatueInteractionKind.Wipe) continue;
                if (recognizedOnly && b.actorKnowledge != AsfrKnowledgeState.Recognized) continue;
                bool direct = b.kind != AsfrStatueInteractionKind.PublicDisplay;
                if (best == null
                    || (direct && !bestIsDirect)
                    || (direct == bestIsDirect
                        && (b.count > best.count
                            || (b.count == best.count && b.lastTick > best.lastTick))))
                {
                    best = b;
                    bestIsDirect = direct;
                }
            }

            return best;
        }

        /// <summary>
        /// Finds a retained actual third-party witness the subject can herself name. Used
        /// only for the separate Witness role/Core witness; never the primary toucher.
        /// </summary>
        public AsfrStatuePendingActorBucket GetPrimaryRecognizedWitnessBucket()
        {
            if (buckets == null) return null;
            AsfrStatuePendingActorBucket best = null;
            for (int i = 0; i < buckets.Count; i++)
            {
                AsfrStatuePendingActorBucket b = buckets[i];
                if (b == null
                    || (b.kind != AsfrStatueInteractionKind.Touch && b.kind != AsfrStatueInteractionKind.Wipe)
                    || b.actualThirdPartyWitness != AsfrEvidenceState.Yes
                    || b.witnessKnowledge != AsfrKnowledgeState.Recognized
                    || (b.exposureKnowledge != AsfrExposureKnowledge.PerceivedAtTime
                        && b.exposureKnowledge != AsfrExposureKnowledge.LearnedLater)
                    || b.witnessThingId < 0
                    || b.witnessThingId == b.actorThingId)
                    continue;
                if (best == null || b.lastTick > best.lastTick || (b.lastTick == best.lastTick && b.count > best.count))
                    best = b;
            }

            return best;
        }

        /// <summary>B2-2: the latest retained whisper whose voice the subject actually recognized.</summary>
        public AsfrStatuePendingActorBucket GetPrimaryRecognizedVoiceBucket()
        {
            return GetLatestRecognizedBucket(AsfrStatueInteractionKind.Whisper);
        }

        /// <summary>B2-2: the latest retained carry segment attributed to a recognized carrier
        /// (only possible through a valid same-actor notice bound at the real pickup).</summary>
        public AsfrStatuePendingActorBucket GetPrimaryRecognizedCarrierBucket()
        {
            return GetLatestRecognizedBucket(AsfrStatueInteractionKind.Carry);
        }

        private AsfrStatuePendingActorBucket GetLatestRecognizedBucket(AsfrStatueInteractionKind kind)
        {
            if (buckets == null) return null;
            AsfrStatuePendingActorBucket best = null;
            for (int i = 0; i < buckets.Count; i++)
            {
                AsfrStatuePendingActorBucket b = buckets[i];
                if (b == null || b.kind != kind || b.actorKnowledge != AsfrKnowledgeState.Recognized
                    || b.actorThingId < 0 || string.IsNullOrWhiteSpace(b.recognitionBasis))
                    continue;
                if (best == null
                    || b.lastTick > best.lastTick
                    || (b.lastTick == best.lastTick && b.count > best.count))
                    best = b;
            }

            return best;
        }

        public AsfrStatuePendingExperienceSummary Clone()
        {
            AsfrStatuePendingExperienceSummary copy = new AsfrStatuePendingExperienceSummary
            {
                totalCount = totalCount,
                totalIntensity = totalIntensity,
                firstTick = firstTick,
                lastTick = lastTick,
                publicCount = publicCount,
                perceptionSchema = perceptionSchema,
                omittedPerceptionFragments = omittedPerceptionFragments,
                omittedPerceptionEvents = omittedPerceptionEvents,
                perceivedKindMask = perceivedKindMask,
                publicExposureEvidenceCount = publicExposureEvidenceCount,
                publicExposureIntensity = publicExposureIntensity,
                privateExposureIntensity = privateExposureIntensity,
                legacyShareDowngraded = legacyShareDowngraded
            };

            if (buckets != null)
            {
                for (int i = 0; i < buckets.Count; i++)
                {
                    AsfrStatuePendingActorBucket b = buckets[i];
                    if (b == null)
                    {
                        continue;
                    }

                    copy.buckets.Add(new AsfrStatuePendingActorBucket
                    {
                        kind = b.kind,
                        actorThingId = b.actorThingId,
                        actorNameSnapshot = b.actorNameSnapshot,
                        locationLabel = b.locationLabel,
                        count = b.count,
                        firstTick = b.firstTick,
                        lastTick = b.lastTick,
                        isPublicLocation = b.isPublicLocation,
                        intensity = b.intensity,
                        mergedInWindow = b.mergedInWindow,
                        actorKnowledge = b.actorKnowledge,
                        recognitionBasis = b.recognitionBasis,
                        locationRisk = b.locationRisk,
                        locationRoleDefName = b.locationRoleDefName,
                        locationKey = b.locationKey,
                        actualThirdPartyWitness = b.actualThirdPartyWitness,
                        witnessThingId = b.witnessThingId,
                        witnessNameSnapshot = b.witnessNameSnapshot,
                        witnessKnowledge = b.witnessKnowledge,
                        exposureKnowledge = b.exposureKnowledge,
                        exposureLearnedTick = b.exposureLearnedTick,
                        voiceEvidence = b.voiceEvidence,
                        subjectiveTimeFeel = b.subjectiveTimeFeel,
                        subjectMaterialKnowledge = b.subjectMaterialKnowledge
                    });
                }
            }

            return copy;
        }
    }

    /// <summary>
    /// B2-2: aggregated facts about one ledger, used to pick truthful first-lucid
    /// feedback. A recognized fact is only set from an explicitly recognized bucket.
    /// </summary>
    public static class AsfrStatueFeedbackFacts
    {
        public const int AnonymousTouch = 1;
        public const int RecognizedTouch = 2;
        public const int AnonymousWipe = 4;
        public const int RecognizedWipe = 8;
        public const int AnonymousCarry = 16;
        public const int RecognizedCarry = 32;
        public const int HeardVoiceOnly = 64;
        public const int RecognizedVoice = 128;
        public const int LegacyAnonymousContactMask = AnonymousTouch | AnonymousWipe;

        public static int FromSummary(
            AsfrStatuePendingExperienceSummary summary,
            out string contactLabel,
            out string voiceLabel,
            out string carryLabel,
            out int anonymousCarryFeel,
            out int recognizedCarryFeel)
        {
            contactLabel = string.Empty;
            voiceLabel = string.Empty;
            carryLabel = string.Empty;
            anonymousCarryFeel = 0;
            recognizedCarryFeel = 0;
            if (summary == null || summary.buckets == null)
            {
                return 0;
            }

            int facts = 0;
            for (int i = 0; i < summary.buckets.Count; i++)
            {
                AsfrStatuePendingActorBucket b = summary.buckets[i];
                if (b == null) continue;
                bool recognized = b.actorKnowledge == AsfrKnowledgeState.Recognized
                    && !string.IsNullOrWhiteSpace(b.recognitionBasis);
                if (b.kind == AsfrStatueInteractionKind.Touch)
                {
                    facts |= recognized ? RecognizedTouch : AnonymousTouch;
                }
                else if (b.kind == AsfrStatueInteractionKind.Wipe)
                {
                    facts |= recognized ? RecognizedWipe : AnonymousWipe;
                }
                else if (b.kind == AsfrStatueInteractionKind.Carry)
                {
                    facts |= recognized ? RecognizedCarry : AnonymousCarry;
                    if (b.subjectiveTimeFeel > 0)
                    {
                        if (recognized) recognizedCarryFeel = b.subjectiveTimeFeel;
                        else anonymousCarryFeel = b.subjectiveTimeFeel;
                    }
                }
                else if (b.kind == AsfrStatueInteractionKind.Whisper)
                {
                    bool recognizedVoice = recognized && b.voiceEvidence == AsfrVoiceEvidence.RecognizedVoice;
                    facts |= recognizedVoice ? RecognizedVoice : HeardVoiceOnly;
                }
                else
                {
                    continue;
                }

                if (recognized)
                {
                    string label = b.actorNameSnapshot ?? string.Empty;
                    if ((b.kind == AsfrStatueInteractionKind.Touch || b.kind == AsfrStatueInteractionKind.Wipe)
                        && string.IsNullOrEmpty(contactLabel)) contactLabel = label;
                    else if (b.kind == AsfrStatueInteractionKind.Whisper && string.IsNullOrEmpty(voiceLabel)) voiceLabel = label;
                    else if (b.kind == AsfrStatueInteractionKind.Carry && string.IsNullOrEmpty(carryLabel)) carryLabel = label;
                }
            }

            return facts;
        }
    }
}
