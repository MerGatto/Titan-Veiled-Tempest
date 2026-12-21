using HarmonyLib;
using Objects.Rockets;

namespace TitanVT
{
    // Older Titan saves used MimasSpaceMap. The game looks up static nodes by template ID
    // before restoring their charts, mining sites and rocket references. Translate only the
    // renamed templates in memory, leaving numeric IDs and the saved deposits intact.
    [HarmonyPatch(typeof(SpaceMap), nameof(SpaceMap.BuildSpaceMapWithSavedReferenceIds))]
    internal static class SpaceMapSavePatch
    {
        internal static void Prefix(SpaceMapData startingMapData, SpaceMapSaveData saveData)
        {
            if (startingMapData?.Id != "TitanVTSpaceMap" || saveData?.Id != "MimasSpaceMap" || saveData.Nodes == null)
                return;

            foreach (var node in saveData.Nodes)
            {
                if (!(node is TemplateNodeReference template)) continue;
                switch (template.TemplateId)
                {
                    case "LowMimas": template.TemplateId = "TitanVTOrbit"; break;
                    case "MimasLowOrbitHub": template.TemplateId = "TitanVTLowOrbitHub"; break;
                    case "Enceladus": template.TemplateId = "TitanVTEnceladus"; break;
                    case "Enceladus01": template.TemplateId = "TitanVTEnceladusWater"; break;
                    case "Enceladus02": template.TemplateId = "TitanVTEnceladusSilver"; break;
                    case "Enceladus03": template.TemplateId = "TitanVTEnceladusNickel"; break;
                    case "Enceladus04": template.TemplateId = "TitanVTEnceladusLead"; break;
                    case "Enceladus05": template.TemplateId = "TitanVTEnceladusSalt"; break;
                    case "Titian": template.TemplateId = "TitanVTMimas"; break;
                    case "Titian01": template.TemplateId = "TitanVTMimasPollutant"; break;
                    case "Titian02": template.TemplateId = "TitanVTMimasNitrousOxide"; break;
                    case "Titian03": template.TemplateId = "TitanVTMimasCobalt"; break;
                    case "Titian04": template.TemplateId = "TitanVTMimasOzone"; break;
                }
            }
        }
    }
}
