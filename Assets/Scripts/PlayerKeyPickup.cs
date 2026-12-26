using TMPro;
using UnityEngine;

public class PlayerKeyPickup : MonoBehaviour
{
    [Header("Key Detection Settings")]
    public LayerMask keyLayer;          // Layer for key objects
    public float pickupRange = 3f;      // How close the player must be to pick up
    private Camera playerCamera;        // Automatically finds your child camera

    [Header("UI Settings")]
    public TMP_Text keyCountText;       // UI text to show key count
    public TMP_Text pickupHintText;     // UI text: "Press E to pick up"

    [Header("Player Random Spawn")]
    public bool spawnPlayerInRandomRoom = true;
    public float minSpawnDistanceFromGranny = 35f;

    [Header("Key Scatter Settings")]
    public bool scatterKeysOnStart = true;
    public float minDistanceFromPlayer = 25f;
    public float minDistanceBetweenKeys = 30f;

    private int keysCollected = 0;      // How many keys player has picked
    private int totalKeys = 3;          // Total number of keys in the level
    private GameObject currentKey;      // Key currently being looked at

    private void Awake()
    {
        if (spawnPlayerInRandomRoom)
            SpawnPlayerInRandomRoom();
    }

    private void SpawnPlayerInRandomRoom()
    {
        System.Collections.Generic.List<Vector3> grannyPositions = new System.Collections.Generic.List<Vector3>();
        System.Collections.Generic.List<Vector3> roomCandidates = new System.Collections.Generic.List<Vector3>();

        foreach (GrannyAI granny in FindObjectsOfType<GrannyAI>())
        {
            if (granny.GetComponentInChildren<Renderer>() != null)
                grannyPositions.Add(granny.transform.position);

            if (granny.wanderPoints == null) continue;
            foreach (Transform wp in granny.wanderPoints)
            {
                if (wp != null)
                    roomCandidates.Add(wp.position);
            }
        }

        if (roomCandidates.Count == 0) return;

        // Filter rooms that are safely far from Granny
        System.Collections.Generic.List<Vector3> safeRooms = new System.Collections.Generic.List<Vector3>();
        foreach (Vector3 pos in roomCandidates)
        {
            bool safe = true;
            foreach (Vector3 gPos in grannyPositions)
            {
                if (Vector3.Distance(pos, gPos) < minSpawnDistanceFromGranny)
                {
                    safe = false;
                    break;
                }
            }
            if (safe) safeRooms.Add(pos);
        }

        var pool = safeRooms.Count > 0 ? safeRooms : roomCandidates;
        Vector3 chosen = pool[Random.Range(0, pool.Count)];

        // Compute exact floor height so the 5x-scaled CharacterController stands cleanly on the floor
        CharacterController cc = GetComponent<CharacterController>();
        float feetToPivot = cc != null
            ? (cc.height * 0.5f - cc.center.y) * transform.lossyScale.y + 0.3f
            : 4.8f;

        Vector3 finalPos = chosen;
        int floorMask = ~keyLayer.value;
        if (Physics.Raycast(chosen + Vector3.up * 6f, Vector3.down, out RaycastHit floorHit, 25f, floorMask, QueryTriggerInteraction.Ignore))
            finalPos = new Vector3(chosen.x, floorHit.point.y + feetToPivot, chosen.z);

        // Temporarily disable CharacterController so Unity applies the teleport cleanly
        if (cc != null) cc.enabled = false;
        transform.position = finalPos;
        if (cc != null) cc.enabled = true;
    }

    private void Start()
    {
        playerCamera = GetComponentInChildren<Camera>();
        if (playerCamera == null)
        {
            UnityEngine.Debug.LogError("❌ No Camera found in children! Assign manually in the inspector.");
        }

        if (pickupHintText != null)
            pickupHintText.gameObject.SetActive(false);

        if (scatterKeysOnStart)
            ScatterKeysAcrossHouse();

        UpdateKeyCountUI();
    }

    private void ScatterKeysAcrossHouse()
    {
        GameObject[] keys = GameObject.FindGameObjectsWithTag("Key");
        if (keys == null || keys.Length == 0) return;

        totalKeys = keys.Length;

        System.Collections.Generic.List<Vector3> candidates = new System.Collections.Generic.List<Vector3>();
        foreach (GrannyAI granny in FindObjectsOfType<GrannyAI>())
        {
            if (granny.wanderPoints == null) continue;
            foreach (Transform wp in granny.wanderPoints)
            {
                if (wp == null) continue;
                if (Vector3.Distance(wp.position, transform.position) >= minDistanceFromPlayer)
                    candidates.Add(wp.position);
            }
        }

        if (candidates.Count < keys.Length) return;

        // Shuffle candidate room positions
        for (int i = candidates.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            Vector3 tmp = candidates[i];
            candidates[i] = candidates[j];
            candidates[j] = tmp;
        }

        System.Collections.Generic.List<Vector3> chosen = new System.Collections.Generic.List<Vector3>();
        float spacing = minDistanceBetweenKeys;

        for (int k = 0; k < keys.Length; k++)
        {
            Vector3 picked = Vector3.zero;
            bool found = false;

            // Try strict spacing first, then relax if needed
            for (int pass = 0; pass < 3 && !found; pass++)
            {
                float reqSpacing = spacing / (pass + 1);
                foreach (Vector3 pos in candidates)
                {
                    bool farEnough = true;
                    foreach (Vector3 c in chosen)
                    {
                        if (Vector3.Distance(c, pos) < reqSpacing)
                        {
                            farEnough = false;
                            break;
                        }
                    }
                    if (farEnough)
                    {
                        picked = pos;
                        found = true;
                        break;
                    }
                }
            }

            if (!found) continue;
            chosen.Add(picked);

            // Snap key neatly onto the floor below the room waypoint
            Vector3 finalPos = picked;
            int floorMask = ~keyLayer.value;
            if (Physics.Raycast(picked + Vector3.up * 5f, Vector3.down, out RaycastHit floorHit, 20f, floorMask, QueryTriggerInteraction.Ignore))
                finalPos = floorHit.point + Vector3.up * 0.5f;

            keys[k].transform.position = finalPos;
        }
    }

    private void Update()
    {
        DetectAndPickupKey();
    }

    private void DetectAndPickupKey()
    {
        if (playerCamera == null) return;

        Ray ray = playerCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0));
        bool keyInSight = false;

        if (Physics.Raycast(ray, out RaycastHit hit, pickupRange, keyLayer))
        {
            if (hit.collider.CompareTag("Key"))
            {
                keyInSight = true;
                currentKey = hit.collider.gameObject;

                if (Input.GetKeyDown(KeyCode.E))
                {
                    CollectKey();
                }
            }
        }

        if (pickupHintText != null)
            pickupHintText.gameObject.SetActive(keyInSight);
    }

    private void CollectKey()
    {
        keysCollected++;
        UpdateKeyCountUI();

        if (currentKey != null)
        {
            AudioSource audio = currentKey.GetComponent<AudioSource>();
            if (audio != null)
                audio.Play();

            Destroy(currentKey, 0.2f);
            currentKey = null;
        }

        UnityEngine.Debug.Log($"🔑 Key collected! ({keysCollected}/{totalKeys})");

        if (pickupHintText != null)
            pickupHintText.gameObject.SetActive(false);

        foreach (GrannyAI granny in FindObjectsOfType<GrannyAI>())
        {
            if (granny.enabled)
                granny.OnKeyCollected(keysCollected, transform.position);
        }
    }

    private void UpdateKeyCountUI()
    {
        if (keyCountText != null)
        {
            keyCountText.text = $"Keys: {keysCollected}/{totalKeys}";
        }
    }

    public bool HasEnoughKeys(int requiredKeys)
    {
        return keysCollected >= requiredKeys;
    }

}
