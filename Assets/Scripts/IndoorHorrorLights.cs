using System.Collections.Generic;
using UnityEngine;

public class IndoorHorrorLights : MonoBehaviour
{
    [Header("Indoor Room Lamps")]
    public bool spawnRoomLamps = true;
    public Color lampColor = new Color(1f, 0.78f, 0.52f); // Warm dim horror bulb
    public float lampIntensity = 90f;                     // Tuned for 5x mansion scale in URP
    public float lampRange = 55f;
    public float lampHeightOffset = 7f;                   // Near ceiling
    public float minLampSpacing = 28f;
    public bool enableSubtleFlicker = true;

    [Header("Player Flashlight (Press F to toggle)")]
    public bool addPlayerFlashlight = true;
    public KeyCode toggleFlashlightKey = KeyCode.F;
    public Color flashlightColor = new Color(1f, 0.95f, 0.85f);
    public float flashlightIntensity = 180f;
    public float flashlightRange = 110f;
    public float flashlightSpotAngle = 62f;

    [Header("Player Soft Fill Light")]
    public float playerFillIntensity = 18f;
    public float playerFillRange = 30f;

    private Light flashlight;
    private readonly List<Light> flickerLamps = new List<Light>();
    private readonly List<float> flickerSeeds = new List<float>();

    void Start()
    {
        if (spawnRoomLamps)
            SpawnIndoorLamps();

        if (addPlayerFlashlight)
            SetupPlayerLights();
    }

    void SpawnIndoorLamps()
    {
        List<Vector3> candidatePositions = new List<Vector3>();

        // Gather room/hallway positions from GrannyAI wanderPoints
        GrannyAI[] grannies = FindObjectsOfType<GrannyAI>();
        foreach (GrannyAI g in grannies)
        {
            if (g.wanderPoints == null) continue;
            foreach (Transform wp in g.wanderPoints)
            {
                if (wp != null)
                    candidatePositions.Add(wp.position);
            }
        }

        // Also include player start position so the starting room is always lit
        GameObject playerObj = GameObject.FindGameObjectWithTag("Player");
        if (playerObj != null)
            candidatePositions.Insert(0, playerObj.transform.position);

        List<Vector3> placed = new List<Vector3>();
        Transform parent = new GameObject("IndoorLamps").transform;

        foreach (Vector3 pos in candidatePositions)
        {
            bool tooClose = false;
            foreach (Vector3 p in placed)
            {
                if (Vector3.Distance(p, pos) < minLampSpacing)
                {
                    tooClose = true;
                    break;
                }
            }
            if (tooClose) continue;

            placed.Add(pos);

            GameObject lampObj = new GameObject($"IndoorLamp_{placed.Count}");
            lampObj.transform.SetParent(parent);
            lampObj.transform.position = pos + Vector3.up * lampHeightOffset;

            Light l = lampObj.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = lampColor;
            l.intensity = lampIntensity;
            l.range = lampRange;
            l.shadows = LightShadows.None;

            if (enableSubtleFlicker && placed.Count % 3 == 0)
            {
                flickerLamps.Add(l);
                flickerSeeds.Add(Random.Range(0f, 100f));
            }
        }
    }

    void SetupPlayerLights()
    {
        Camera cam = Camera.main;
        if (cam == null)
        {
            GameObject p = GameObject.FindGameObjectWithTag("Player");
            if (p != null) cam = p.GetComponentInChildren<Camera>();
        }
        if (cam == null) return;

        // Spot flashlight attached to player camera
        GameObject flashObj = new GameObject("PlayerFlashlight");
        flashObj.transform.SetParent(cam.transform, false);
        flashObj.transform.localPosition = new Vector3(0f, -0.05f, 0.2f);
        flashObj.transform.localRotation = Quaternion.identity;

        flashlight = flashObj.AddComponent<Light>();
        flashlight.type = LightType.Spot;
        flashlight.color = flashlightColor;
        flashlight.intensity = flashlightIntensity;
        flashlight.range = flashlightRange;
        flashlight.spotAngle = flashlightSpotAngle;
        flashlight.innerSpotAngle = flashlightSpotAngle * 0.45f;
        flashlight.shadows = LightShadows.None;

        // Soft fill light so immediate surroundings are never pitch black
        if (playerFillIntensity > 0f)
        {
            GameObject fillObj = new GameObject("PlayerSoftFill");
            fillObj.transform.SetParent(cam.transform, false);
            fillObj.transform.localPosition = Vector3.zero;

            Light fill = fillObj.AddComponent<Light>();
            fill.type = LightType.Point;
            fill.color = new Color(0.7f, 0.78f, 0.95f);
            fill.intensity = playerFillIntensity;
            fill.range = playerFillRange;
            fill.shadows = LightShadows.None;
        }
    }

    void Update()
    {
        if (flashlight != null && Input.GetKeyDown(toggleFlashlightKey))
            flashlight.enabled = !flashlight.enabled;

        if (enableSubtleFlicker && flickerLamps.Count > 0)
        {
            float t = Time.time;
            for (int i = 0; i < flickerLamps.Count; i++)
            {
                if (flickerLamps[i] == null) continue;
                float noise = Mathf.PerlinNoise(t * 4.5f, flickerSeeds[i]);
                flickerLamps[i].intensity = lampIntensity * Mathf.Lerp(0.75f, 1.08f, noise);
            }
        }
    }
}

