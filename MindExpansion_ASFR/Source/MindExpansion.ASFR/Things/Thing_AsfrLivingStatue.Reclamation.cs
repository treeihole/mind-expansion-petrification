namespace MindExpansion.ASFR
{
    public sealed partial class Thing_AsfrLivingStatue
    {
        /// <summary>
        /// The material defName actually stored on this statue, without the legacy
        /// MaterialDefName fallback to MEASFR_Marble. Reclamation must never infer marble
        /// from missing/unknown data (#35).
        /// </summary>
        public string StoredMaterialDefName
        {
            get { return materialDefName ?? string.Empty; }
        }
    }
}
