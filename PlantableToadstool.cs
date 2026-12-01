using System;
using BepInEx;
using BepInEx.Configuration;
using Jotunn.Configs;
using Jotunn.Entities;
using Jotunn.Managers;
using Jotunn.Utils;
using UnityEngine;
using Quaternion = UnityEngine.Quaternion;
using Vector3 = UnityEngine.Vector3;

namespace JotunnModStub
{
    // Shows a stump while the mushroom is picked. Pickable hides the mushroom model when picked and
    // shows it again on respawn, so we simply mirror that state.
    internal class StumpToggle : MonoBehaviour
    {
        private GameObject mushroom;
        private GameObject stump;

        private void Awake()
        {
            // Looked up by name because private fields on a prefab component are not copied on Instantiate.
            Transform m = transform.Find("ToadstoolVisual");
            Transform s = transform.Find("ToadstoolStump");
            mushroom = m != null ? m.gameObject : null;
            stump = s != null ? s.gameObject : null;
        }

        private void OnEnable()
        {
            InvokeRepeating(nameof(Refresh), 0f, 0.5f);
        }

        private void OnDisable()
        {
            CancelInvoke(nameof(Refresh));
        }

        private void Refresh()
        {
            if (mushroom == null || stump == null) return;

            bool picked = !mushroom.activeSelf;
            if (stump.activeSelf != picked)
            {
                stump.SetActive(picked);
            }
        }
    }

    [BepInPlugin(PluginGUID, PluginName, PluginVersion)]
    [BepInDependency(Jotunn.Main.ModGuid)]
    // Server and every client must run the same mod version, otherwise Jotunn blocks the connection
    // instead of letting mismatched prefabs cause desync errors.
    [NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
    internal class JotunnModStub : BaseUnityPlugin
    {
        public const string PluginGUID = "com.midge.plantabletoadstool";
        public const string PluginName = "Plantable Toadstool";
        public const string PluginVersion = "1.2.3";

        // Unique, mod-prefixed prefab names. These are written into world saves, so never change them after release.
        private const string GrownPrefabName = "midge_Pickable_Toadstool";
        private const string SaplingPrefabName = "midge_sapling_Toadstool";

        // Vanilla prefabs used ONLY as component templates (ZNetView, Pickable, Plant, Piece, layers, effects).
        // All of their models and drops are stripped and replaced below.
        private const string ItemPrefabName = "MushroomBzerker";
        private const string PickableTemplateName = "Pickable_Mushroom_JotunPuffs";
        private const string SaplingTemplateName = "sapling_jotunpuffs";

        private ConfigEntry<float> growTimeSeconds;
        private ConfigEntry<int> harvestAmount;
        private ConfigEntry<bool> requireCultivatedGround;

        private GameObject grownPrefab;
        private GameObject saplingPrefab;

        private void Awake()
        {
            // Admin-only entries are synced from the server to clients by Jotunn.
            growTimeSeconds = BindSynced("Growth", "GrowTimeSeconds", 14400f, "Seconds for a planted toadstool to mature, and for a harvested one to regrow.");
            harvestAmount = BindSynced("Harvest", "AmountPerHarvest", 3, "Toadstools received per harvest.");
            requireCultivatedGround = BindSynced("Planting", "RequireCultivatedGround", true, "If true, toadstools can only be planted on ground tilled with the Cultivator.");

            growTimeSeconds.SettingChanged += (s, e) => ApplyConfig();
            harvestAmount.SettingChanged += (s, e) => ApplyConfig();
            requireCultivatedGround.SettingChanged += (s, e) => ApplyConfig();

            // Re-apply once the server's values arrive so everyone uses identical numbers.
            SynchronizationManager.OnConfigurationSynchronized += (s, e) => ApplyConfig();

            PrefabManager.OnVanillaPrefabsAvailable += CreatePlantableToadstool;
        }

        private ConfigEntry<T> BindSynced<T>(string section, string key, T defaultValue, string description)
        {
            return Config.Bind(section, key, defaultValue,
                new ConfigDescription(description, null, new ConfigurationManagerAttributes { IsAdminOnly = true }));
        }

        private void CreatePlantableToadstool()
        {
            PrefabManager.OnVanillaPrefabsAvailable -= CreatePlantableToadstool;

            try
            {
                GameObject itemPrefab = PrefabManager.Instance.GetPrefab(ItemPrefabName);
                GameObject pickableTemplate = PrefabManager.Instance.GetPrefab(PickableTemplateName);
                GameObject saplingTemplate = PrefabManager.Instance.GetPrefab(SaplingTemplateName);

                if (itemPrefab == null || pickableTemplate == null || saplingTemplate == null)
                {
                    Jotunn.Logger.LogError("Plantable Toadstool: could not find required vanilla prefabs.");
                    return;
                }

                ItemDrop itemDrop = itemPrefab.GetComponent<ItemDrop>();
                if (itemDrop == null)
                {
                    Jotunn.Logger.LogError("Plantable Toadstool: toadstool item has no ItemDrop.");
                    return;
                }

                BuildGrownPrefab(itemPrefab, pickableTemplate);
                BuildSaplingPrefab(itemPrefab, saplingTemplate);
                ApplyConfig();

                // Cultivator build menu entry
                PieceConfig pieceConfig = new PieceConfig
                {
                    Name = "Toadstool",
                    Description = "Plant a Toadstool to harvest more.",
                    PieceTable = PieceTables.Cultivator,
                    Icon = itemDrop.m_itemData.GetIcon(),
                    Requirements = new[] { new RequirementConfig(ItemPrefabName, 1, 0, true) }
                };
                PieceManager.Instance.AddPiece(new CustomPiece(saplingPrefab, false, pieceConfig));
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogError("Plantable Toadstool failed to initialise: " + ex);
            }
        }

        // ---------- Harvestable (grown) plant ----------

        private void BuildGrownPrefab(GameObject itemPrefab, GameObject template)
        {
            grownPrefab = PrefabManager.Instance.CreateClonedPrefab(GrownPrefabName, template);
            ClearChildren(grownPrefab);

            Pickable pickable = grownPrefab.GetComponent<Pickable>();
            pickable.m_itemPrefab = itemPrefab;
            pickable.m_overrideName = "Toadstool";
            pickable.m_extraDrops = new DropTable(); // no leftover Jotun Puffs drops

            GameObject visual = AddVisual(grownPrefab.transform, "ToadstoolVisual", itemPrefab, 1.3f, Quaternion.identity, null);
            pickable.m_hideWhenPicked = visual;

            // Flat-capped stump left behind while picked, same footprint as a freshly planted toadstool
            GameObject stump = AddVisual(grownPrefab.transform, "ToadstoolStump", itemPrefab, 0.75f,
                Quaternion.identity, new Color(0.55f, 0.5f, 0.45f, 1f));
            if (stump != null)
            {
                stump.transform.localScale = new Vector3(0.75f, 0.26f, 0.75f); // width matches sapling, squashed flat
                stump.SetActive(false);
                grownPrefab.AddComponent<StumpToggle>();
            }

            EnsureRootCollider(grownPrefab);
            PrefabManager.Instance.AddPrefab(grownPrefab); // harmless if Jotunn already registered it
        }

        // ---------- Planted sapling ----------

        private void BuildSaplingPrefab(GameObject itemPrefab, GameObject template)
        {
            saplingPrefab = PrefabManager.Instance.CreateClonedPrefab(SaplingPrefabName, template);
            ClearChildren(saplingPrefab);

            // Healthy: normal toadstool. Unhealthy: darker, smaller, drooping. Plant toggles these two objects itself.
            GameObject healthy = new GameObject("healthy");
            healthy.transform.SetParent(saplingPrefab.transform, false);
            AddVisual(healthy.transform, "ToadstoolHealthy", itemPrefab, 0.75f, Quaternion.identity, null);

            GameObject unhealthy = new GameObject("unhealthy");
            unhealthy.transform.SetParent(saplingPrefab.transform, false);
            AddVisual(unhealthy.transform, "ToadstoolUnhealthy", itemPrefab, 0.6f,
                Quaternion.Euler(0f, 0f, 25f), new Color(0.45f, 0.4f, 0.35f, 1f));
            unhealthy.SetActive(false);

            Plant plant = saplingPrefab.GetComponent<Plant>();
            plant.m_name = "Toadstool";
            plant.m_grownPrefabs = new[] { grownPrefab };
            plant.m_healthy = healthy;
            plant.m_unhealthy = unhealthy;

            // No biome / climate restrictions
            plant.m_biome = AllBiomes();
            plant.m_tolerateHeat = true;
            plant.m_tolerateCold = true;

            Piece piece = saplingPrefab.GetComponent<Piece>();
            if (piece != null)
            {
                piece.m_onlyInBiome = (Heightmap.Biome)0;
            }

            EnsureRootCollider(saplingPrefab);
        }

        // ---------- Config ----------

        private void ApplyConfig()
        {
            if (saplingPrefab != null)
            {
                Plant plant = saplingPrefab.GetComponent<Plant>();
                if (plant != null)
                {
                    plant.m_growTime = growTimeSeconds.Value;
                    plant.m_growTimeMax = growTimeSeconds.Value;
                    plant.m_needCultivatedGround = requireCultivatedGround.Value;
                }

                Piece piece = saplingPrefab.GetComponent<Piece>();
                if (piece != null)
                {
                    piece.m_cultivatedGroundOnly = requireCultivatedGround.Value;
                }
            }

            if (grownPrefab != null)
            {
                Pickable pickable = grownPrefab.GetComponent<Pickable>();
                if (pickable != null)
                {
                    pickable.m_respawnTimeMinutes = growTimeSeconds.Value / 60f; // regrow time == grow time
                    pickable.m_amount = harvestAmount.Value;
                }
            }
        }

        // ---------- Helpers ----------

        private static Heightmap.Biome AllBiomes()
        {
            Heightmap.Biome all = (Heightmap.Biome)0;
            foreach (Heightmap.Biome b in Enum.GetValues(typeof(Heightmap.Biome)))
            {
                all |= b;
            }
            return all;
        }

        private static void ClearChildren(GameObject go)
        {
            for (int i = go.transform.childCount - 1; i >= 0; i--)
            {
                UnityEngine.Object.DestroyImmediate(go.transform.GetChild(i).gameObject);
            }
        }

        // Clones the toadstool item's model under 'parent'. Returns null (and logs) if the model can't be found.
        private static GameObject AddVisual(Transform parent, string name, GameObject sourceItem, float scale,
            Quaternion rotation, Color? tint)
        {
            Transform attach = sourceItem.transform.Find("attach");
            if (attach == null)
            {
                Jotunn.Logger.LogWarning("Plantable Toadstool: toadstool item has no 'attach' model.");
                return null;
            }

            GameObject visual = UnityEngine.Object.Instantiate(attach.gameObject, parent);
            visual.name = name;
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = rotation;
            visual.transform.localScale = Vector3.one * scale;

            // The visual must be purely cosmetic
            foreach (Collider c in visual.GetComponentsInChildren<Collider>(true))
                UnityEngine.Object.DestroyImmediate(c);
            foreach (LODGroup l in visual.GetComponentsInChildren<LODGroup>(true))
                UnityEngine.Object.DestroyImmediate(l);

            foreach (MeshRenderer r in visual.GetComponentsInChildren<MeshRenderer>(true))
            {
                r.enabled = true;

                if (tint.HasValue)
                {
                    Material[] source = r.sharedMaterials;
                    Material[] tinted = new Material[source.Length];
                    for (int i = 0; i < source.Length; i++)
                    {
                        if (source[i] == null) continue;
                        tinted[i] = new Material(source[i]);
                        tinted[i].color = source[i].color * tint.Value;
                    }
                    r.sharedMaterials = tinted;
                }
            }

            return visual;
        }

        // Pickable/Plant need something to hit with the interaction raycast once child colliders are gone.
        private static void EnsureRootCollider(GameObject go)
        {
            if (go.GetComponent<Collider>() != null) return;

            CapsuleCollider col = go.AddComponent<CapsuleCollider>();
            col.radius = 0.3f;
            col.height = 0.6f;
            col.center = new Vector3(0f, 0.3f, 0f);
        }
    }
}
