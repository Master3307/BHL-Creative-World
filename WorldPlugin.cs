using System;
using System.Collections.Generic;
using System.Linq;
using BattleheartMods;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AI;

/// <summary>Adds an empty meadow to the places of the first town, to try things out.</summary>
[BepInPlugin(Guid, "BHL Creative World", "1.0.0")]
[BepInDependency(Library.Guid)]
public class WorldPlugin : BaseUnityPlugin
{
    private const string Guid = "de.mrkoby07.bhl.creativeworld", Id = "meadow";
    // The meadow grows out of this level: its exit, light and grass are used, the rest is switched off.
    private const string Level = "random_road", Ground = "Village1";

    private static ConfigEntry<float> size;
    private static ConfigEntry<bool> freeDeath;

    private static float? usualLoss;

    private static ManualLogSource log;
    private void Awake()
    {
        log = Logger;
        size = Config.Bind("World", "Size", 100f, new ConfigDescription("Length of one side. The town square is about 40.", new AcceptableValueRange<float>(40, 200)));
        freeDeath = Config.Bind("World", "Dying is free", true, "You lose no gold when you die there.");

        // One more line under the town on the map, below the places it already has.
        Library.AddPlace(Guid, Id, "Eston", place =>
        {
            place.Field("Name").SetValue("Creative World");
            place.Field("levelName").SetValue(Level);
            place.Field("doorName").SetValue("Exit_Main");
            place.Field("level").SetValue(0);
            place.Field("random").SetValue(false);
            place.Field("skillSwapAllowed").SetValue(true);
            foreach (var name in new[] { "questLink", "questHide" })
                place.Field(name).SetValue(Array.CreateInstance(AccessTools.TypeByName("QuestRequirement"), 0));
        });

        var harmony = new Harmony(Info.Metadata.GUID);
        harmony.Patch(AccessTools.Method("MotherBrain_Ground:loadEnvironment"), prefix: new HarmonyMethod(typeof(WorldPlugin), nameof(BeforeLevel)));
    }

    /// <summary>Runs when a level is there but the hero isn't yet.</summary>
    public static void BeforeLevel(object __instance)
    {
        var database = Traverse.Create(__instance).Field("DB");
        var loss = database.Field("goldLostOnDeath");
        if (usualLoss.HasValue) loss.SetValue(usualLoss.Value);
        usualLoss = null;
        if (database.Field("activeZone").GetValue<Vector2>() != Library.PlaceNumber(Guid, Id) || database.Field("levelToLoad").GetValue<string>() != Level) return;

        if (freeDeath.Value)
        {
            usualLoss = loss.GetValue<float>();
            loss.SetValue(0f);
        }
        Build(GameObject.Find("Exit_Main").transform);
        log.LogInfo("Built the Creative World, " + size.Value + " long on each side");
    }

    private static void Build(Transform exit)
    {
        // Switched off instead of removed, because the game still holds on to some of it.
        foreach (var root in exit.gameObject.scene.GetRootGameObjects())
        {
            if (root.GetComponentInChildren<Light>() && !root.GetComponentInChildren<Renderer>()) continue;
            if (!exit.IsChildOf(root.transform)) root.SetActive(false);
        }
        for (var parent = exit; parent.parent; parent = parent.parent)
            foreach (Transform other in parent.parent) if (other != parent) other.gameObject.SetActive(false);

        // The way out is in the middle of one side.
        var away = -exit.forward;
        away.y = 0;
        var turn = Quaternion.LookRotation(away.normalized);
        var middle = exit.position + turn * Vector3.forward * (size.Value / 2 - 3);
        middle.y = 0;
        Meadow(middle, turn);

        NavMesh.RemoveAllNavMeshData();
        var floor = new NavMeshBuildSource
        {
            shape = NavMeshBuildSourceShape.Box, size = new Vector3(size.Value, 1, size.Value), transform = Matrix4x4.TRS(new Vector3(0, -.5f, 0), Quaternion.identity, Vector3.one)
        };
        NavMesh.AddNavMeshData(NavMeshBuilder.BuildNavMeshData(NavMesh.GetSettingsByIndex(0), new List<NavMeshBuildSource> { floor },
            new Bounds(Vector3.zero, new Vector3(size.Value + 2, 10, size.Value + 2)), middle, turn));
    }

    // One piece of grass that goes on far behind the border, where it gets darker, so no edge is ever in view.
    private static void Meadow(Vector3 middle, Quaternion turn)
    {
        float half = size.Value / 2, tile = 9;
        var rings = new[] { half, half + 3, half + 90 };
        var light = new[] { Color.white, new Color(.45f, .45f, .5f), new Color(.3f, .3f, .35f) };
        var points = new List<Vector3> { Vector3.zero };
        var colours = new List<Color> { Color.white };
        var faces = new List<int>();
        for (var ring = 0; ring < 3; ring++)
            for (var corner = 0; corner < 4; corner++)
            {
                points.Add(Quaternion.Euler(0, corner * 90, 0) * new Vector3(rings[ring], 0, rings[ring]));
                colours.Add(light[ring]);
                int here = 1 + ring * 4 + corner, next = 1 + ring * 4 + (corner + 1) % 4;
                if (ring == 0) faces.AddRange(new[] { 0, here, next });
                else faces.AddRange(new[] { here - 4, here, next, here - 4, next, next - 4 });
            }

        var mesh = new Mesh { vertices = points.ToArray(), colors = colours.ToArray(), triangles = faces.ToArray(), uv = points.Select(p => new Vector2(p.x, p.z) / tile).ToArray() };
        mesh.RecalculateBounds();
        var meadow = new GameObject("EnvironmentMaterial"); // the game looks for this name to dim the ground during strong attacks
        meadow.transform.position = middle;
        meadow.transform.rotation = turn;
        meadow.AddComponent<MeshFilter>().sharedMesh = mesh;
        // This shader needs no baked light. Drawn first, because it doesn't hide what is behind it by itself.
        var grass = new Material(Shader.Find("Sprites/Default")) { mainTexture = Grass(), renderQueue = 1000 };
        meadow.AddComponent<MeshRenderer>().sharedMaterial = grass;
        // Without one for the props too, the game reports an error in every frame.
        new GameObject("EnvironmentMaterial_Props").AddComponent<MeshRenderer>().sharedMaterial = grass;
    }

    // Cuts the grass out of the town's picture and makes it as bright as the town's light does.
    private static Texture2D Grass()
    {
        var town = Resources.FindObjectsOfTypeAll<Texture2D>().First(t => t.name == Ground);
        var buffer = RenderTexture.GetTemporary(town.width, town.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var previous = RenderTexture.active;
        Graphics.Blit(town, buffer);
        RenderTexture.active = buffer;
        var part = town.width / 4;
        // Read as a whole, because reading a part starts at the top on some graphics cards and at the bottom on others.
        var copy = new Texture2D(town.width, town.height, TextureFormat.RGBA32, false);
        copy.ReadPixels(new Rect(0, 0, town.width, town.height), 0, 0);
        RenderTexture.active = previous;
        RenderTexture.ReleaseTemporary(buffer);
        var grass = new Texture2D(part, part, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat, anisoLevel = 4 };
        grass.SetPixels(copy.GetPixels(0, 0, part, part).Select(p => new Color(p.r * 1.45f, p.g * 1.4f, p.b * 1.15f)).ToArray());
        grass.Apply(true, true);
        UnityEngine.Object.Destroy(copy);
        return grass;
    }
}
