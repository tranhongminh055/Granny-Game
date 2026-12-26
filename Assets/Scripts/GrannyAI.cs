using System.Collections;
using UnityEngine;
using UnityEngine.AI;

[RequireComponent(typeof(NavMeshAgent))]
public class GrannyAI : MonoBehaviour
{
    [Header("References")]
    public Transform player;
    public NavMeshAgent agent;
    public Animator animator;
    public GameObject gameOverPanel;

    [Header("Behavior Settings")]
    public Transform[] wanderPoints;
    public float wanderSpeed = 2f;
    public float chaseSpeed = 5f;
    public float attackDistance = 2f;
    public float viewRadius = 10f;
    [Range(0, 360)] public float viewAngle = 90f;
    public float memoryDuration = 4f;
    public float investigateTimeout = 6f;
    public float soundReactionRadius = 20f;

    [Header("Smart & Hard AI Settings")]
    public float footstepHearingRadius = 32f;   // Hears moving player through walls within this range
    public float footstepSpeedThreshold = 3.5f; // Player speed needed to make audible footsteps
    public float predictLeadTime = 0.45f;       // Lead target when chasing to cut off corners
    [Range(0f, 1f)]
    public float huntPatrolBias = 0.4f;         // Chance to patrol toward player's general area
    public float difficultyScalePerKey = 0.15f; // Speed & senses boost per key collected

    [Header("Debug")]
    public bool debugLogs = true;

    private enum State { Wander, Investigate, Chase, Attack }
    private State state = State.Wander;

    private int currentWanderIndex = 0;
    private int lastWanderIndex = -1;
    private Vector3 investigateTarget;
    private float lastSeenTime = -999f;
    private Vector3 lastKnownPlayerPos;
    private Vector3 prevPlayerPos;
    private Vector3 playerVelocity;
    private float nextFootstepCheckTime = 0f;
    private float baseWanderSpeed;
    private float baseChaseSpeed;
    private float baseViewRadius;
    private float baseHearingRadius;
    private int alertLevel = 0;
    private bool playerCaught = false;
    private float nextDebugTime = 0f;
    private float directChaseUntil = 0f;
    private Vector3 lastProgressPos;
    private float stuckTimer = 0f;
    private NavMeshPath reusablePath;

    // Position we decided this frame. Applied in LateUpdate so that
    // neither the Animator nor the NavMeshAgent can snap Granny back.
    private Vector3 desiredPosition;
    private Quaternion desiredRotation;

    void Awake()
    {
        // Leftover invisible "GrannyParent" objects also carry this script.
        // An AI with no visible mesh must not chase / kill the player.
        if (GetComponentInChildren<Renderer>() == null)
        {
            if (debugLogs)
                Debug.Log($"[GrannyAI] '{name}' has no visible mesh -> AI disabled.");
            NavMeshAgent a = GetComponent<NavMeshAgent>();
            if (a != null) a.enabled = false;
            enabled = false;
            return;
        }

        if (player == null)
        {
            GameObject p = GameObject.FindGameObjectWithTag("Player");
            if (p != null) player = p.transform;
        }

        if (agent == null) agent = GetComponent<NavMeshAgent>();
        if (animator == null) animator = GetComponent<Animator>();

        // The HorrorAunt model is a static OBJ mesh (no skeleton).
        // An Animator on its root can only overwrite the root Transform,
        // which pins Granny in place. Disable root motion / root animator.
        Animator rootAnimator = GetComponent<Animator>();
        if (rootAnimator != null)
        {
            rootAnimator.applyRootMotion = false;
            if (GetComponentInChildren<SkinnedMeshRenderer>() == null)
                rootAnimator.enabled = false;
        }
        if (animator != null)
            animator.applyRootMotion = false;

        // Boost base stats for a smarter, more dangerous Granny
        wanderSpeed = Mathf.Max(wanderSpeed, 9.5f);
        chaseSpeed = Mathf.Max(chaseSpeed, 18.5f);
        viewAngle = Mathf.Max(viewAngle, 145f);
        memoryDuration = Mathf.Max(memoryDuration, 7f);

        baseWanderSpeed = wanderSpeed;
        baseChaseSpeed = chaseSpeed;
        baseViewRadius = viewRadius;
        baseHearingRadius = footstepHearingRadius;

        // We move the Transform ourselves in LateUpdate.
        agent.updatePosition = false;
        agent.updateRotation = false;
        agent.radius = Mathf.Min(agent.radius, 1.2f);
        agent.angularSpeed = 420f;
        agent.acceleration = 50f;
        agent.autoBraking = false;
        agent.stoppingDistance = 0.5f;
        agent.speed = wanderSpeed;

        desiredPosition = transform.position;
        desiredRotation = transform.rotation;
        lastProgressPos = desiredPosition;
        if (player != null) prevPlayerPos = player.position;
        reusablePath = new NavMeshPath();
    }

    void Start()
    {
        if (player != null) prevPlayerPos = player.position;
        SnapAgentToNavMesh();

        if (debugLogs)
            Debug.Log($"[GrannyAI] Start | player={(player ? player.name : "NULL")} | isOnNavMesh={agent.isOnNavMesh} | pos={transform.position}");

        GoToNextWanderPoint();
    }

    void SnapAgentToNavMesh()
    {
        if (agent.isOnNavMesh) return;
        if (NavMesh.SamplePosition(transform.position, out NavMeshHit hit, 30f, NavMesh.AllAreas))
            agent.Warp(hit.position);
        else if (debugLogs)
            Debug.LogWarning("[GrannyAI] Granny is not near any NavMesh. Chase will use direct movement.");
    }

    // ---------------------------------------------------------------- UPDATE

    void Update()
    {
        if (playerCaught || player == null) return;

        // Track player velocity for footstep hearing & predictive chase interception
        if (Time.deltaTime > 0.0001f)
        {
            Vector3 instantVel = (player.position - prevPlayerPos) / Time.deltaTime;
            instantVel.y = 0f;
            playerVelocity = Vector3.Lerp(playerVelocity, instantVel, 8f * Time.deltaTime);
            prevPlayerPos = player.position;
        }

        bool sees = PlayerInSight();
        float dist = FlatDistance(transform.position, player.position);

        if (sees)
        {
            lastSeenTime = Time.time;
            lastKnownPlayerPos = player.position;
            if (state != State.Chase && state != State.Attack)
                ChangeState(State.Chase);
        }
        else if (Time.time >= nextFootstepCheckTime && state != State.Chase && state != State.Attack)
        {
            // Listen for player footsteps nearby (even through walls)
            nextFootstepCheckTime = Time.time + 0.35f;
            if (dist <= footstepHearingRadius && playerVelocity.magnitude >= footstepSpeedThreshold)
            {
                investigateTarget = player.position;
                if (state != State.Investigate)
                    ChangeState(State.Investigate);
            }
        }

        switch (state)
        {
            case State.Wander: DoWander(); break;
            case State.Investigate: DoInvestigate(); break;
            case State.Chase: DoChase(sees, dist); break;
            case State.Attack: break;
        }

        if (debugLogs && state == State.Chase && Time.time >= nextDebugTime)
        {
            nextDebugTime = Time.time + 1f;
            Debug.Log($"[GrannyAI] Chasing | dist={dist:F1} | sees={sees} | onNavMesh={agent.isOnNavMesh} | path={agent.pathStatus} | direct={Time.time < directChaseUntil} | pos={transform.position}");
        }
    }

    void LateUpdate()
    {
        if (playerCaught) return;

        // Apply our movement AFTER Animator + NavMeshAgent have run.
        transform.position = desiredPosition;
        transform.rotation = desiredRotation;

        // Keep the agent's internal simulation in sync with where we really are.
        if (agent.isOnNavMesh)
            agent.nextPosition = FeetPosition(desiredPosition);
    }

    // ---------------------------------------------------------------- STATES

    void DoWander()
    {
        agent.speed = wanderSpeed;
        if (!agent.isOnNavMesh)
        {
            SnapAgentToNavMesh();
            if (!agent.isOnNavMesh && wanderPoints != null && wanderPoints.Length > 0)
            {
                Transform wp = wanderPoints[currentWanderIndex % wanderPoints.Length];
                if (wp != null)
                {
                    if (FlatDistance(desiredPosition, wp.position) <= 2f || !MoveDirect(wp.position, wanderSpeed))
                        currentWanderIndex = (currentWanderIndex + 1) % wanderPoints.Length;
                }
                PlayAnim("Walk");
                return;
            }
            return;
        }

        if (!agent.pathPending && (!agent.hasPath || agent.pathStatus != NavMeshPathStatus.PathComplete || agent.remainingDistance <= 1.2f))
            GoToNextWanderPoint();

        bool moved = MoveAlongAgentPath(wanderSpeed);

        // Zero-pause continuous patrol: immediately pick next reachable waypoint and keep moving
        if (!moved || IsStuck(0.4f))
        {
            ResetStuckTracker();
            GoToNextWanderPoint();
            moved = MoveAlongAgentPath(wanderSpeed);

            // Absolute failsafe: if NavMesh still has no path, walk directly toward current waypoint
            if (!moved && wanderPoints != null && wanderPoints.Length > 0)
            {
                Transform wp = wanderPoints[currentWanderIndex % wanderPoints.Length];
                if (wp != null)
                {
                    moved = MoveDirect(wp.position, wanderSpeed);
                    if (!moved || FlatDistance(desiredPosition, wp.position) <= 3f)
                        currentWanderIndex = (currentWanderIndex + 1) % wanderPoints.Length;
                }
            }
        }

        PlayAnim(moved ? "Walk" : "Idle");
    }

    void DoInvestigate()
    {
        // Move faster when investigating sounds (alerted)
        float alertSpeed = Mathf.Lerp(wanderSpeed, chaseSpeed, 0.45f);
        agent.speed = alertSpeed;
        if (!agent.isOnNavMesh)
        {
            SnapAgentToNavMesh();
            ChangeState(State.Wander);
            GoToNextWanderPoint();
            return;
        }

        if ((agent.destination - investigateTarget).sqrMagnitude > 1f)
            agent.SetDestination(investigateTarget);

        bool moved = MoveAlongAgentPath(alertSpeed);
        PlayAnim("Walk");

        // Never stand still waiting: once reached or blocked, immediately resume continuous patrol
        bool reachedOrBlocked = !agent.pathPending && (
            !moved ||
            agent.remainingDistance <= 1.5f ||
            agent.pathStatus != NavMeshPathStatus.PathComplete ||
            IsStuck(0.5f)
        );

        if (reachedOrBlocked)
        {
            ChangeState(State.Wander);
            GoToNextWanderPoint();
        }
    }

    bool IsStuck(float timeout)
    {
        if (FlatDistance(desiredPosition, lastProgressPos) >= 0.8f)
        {
            lastProgressPos = desiredPosition;
            stuckTimer = 0f;
            return false;
        }
        stuckTimer += Time.deltaTime;
        return stuckTimer >= timeout;
    }

    void ResetStuckTracker()
    {
        lastProgressPos = desiredPosition;
        stuckTimer = 0f;
    }

    void DoChase(bool sees, float dist)
    {
        // Close enough -> attack
        if (dist <= attackDistance + 1.0f)
        {
            ChangeState(State.Attack);
            StartCoroutine(AttackPlayer());
            return;
        }

        bool moved = false;
        Vector3 before = desiredPosition;
        float expectedStep = chaseSpeed * Time.deltaTime;

        // Predict slightly ahead of a running player to cut off corners/doorways
        Vector3 chaseTarget = sees ? player.position : lastKnownPlayerPos;
        if (sees && dist > attackDistance + 4f && playerVelocity.magnitude > 2f)
        {
            Vector3 predicted = player.position + Vector3.ClampMagnitude(playerVelocity * predictLeadTime, 12f);
            if (!WouldHitWall(player.position, (predicted - player.position).normalized, Vector3.Distance(player.position, predicted), out _))
                chaseTarget = predicted;
        }

        // 1) Use NavMesh only if its path really ends where Granny can attack from
        //    (Granny may stand on a small, disconnected NavMesh island).
        if (agent.isOnNavMesh && Time.time >= directChaseUntil)
        {
            agent.speed = chaseSpeed;
            agent.SetDestination(chaseTarget);

            if (!agent.pathPending && agent.hasPath && agent.path.corners.Length >= 2)
            {
                Vector3 pathEnd = agent.path.corners[agent.path.corners.Length - 1];
                bool reachesPlayer = agent.pathStatus == NavMeshPathStatus.PathComplete
                                     && FlatDistance(pathEnd, chaseTarget) <= attackDistance + 1.5f;

                if (reachesPlayer)
                {
                    MoveAlongAgentPath(chaseSpeed);
                    float stepTaken = FlatDistance(before, desiredPosition);
                    // A real step is roughly one frame of movement.
                    // A big jump means we got snapped back onto a NavMesh island -> reject.
                    moved = stepTaken >= expectedStep * 0.3f && stepTaken <= expectedStep * 1.5f + 0.05f;
                }

                if (!moved)
                {
                    desiredPosition = before;
                    directChaseUntil = Time.time + 2f; // stop fighting with NavMesh for a while
                }
            }
        }

        // 2) Fallback: go straight at the chase target
        if (!moved)
        {
            moved = MoveDirect(chaseTarget, chaseSpeed);
        }

        PlayAnim(moved ? "Run" : "Idle");

        // Lost the player for too long -> investigate last known spot
        if (!sees && Time.time - lastSeenTime > memoryDuration)
        {
            investigateTarget = lastKnownPlayerPos;
            ChangeState(State.Investigate);
        }
    }

    // ---------------------------------------------------------------- MOVEMENT

    // Moves desiredPosition toward the next corner of the agent path.
    bool MoveAlongAgentPath(float speed)
    {
        if (!agent.hasPath || agent.path.corners.Length < 2) return false;

        Vector3[] corners = agent.path.corners;
        Vector3 navPos = FeetPosition(desiredPosition);

        // Find the first corner that is not basically where we are.
        if (FlatDistance(navPos, corners[corners.Length - 1]) <= 0.5f)
            return false;

        Vector3 next = corners[corners.Length - 1];
        for (int i = 1; i < corners.Length; i++)
        {
            if (FlatDistance(navPos, corners[i]) > 0.35f) { next = corners[i]; break; }
        }

        Vector3 dir = next - navPos;
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.0001f) return false;

        Vector3 step = dir.normalized * speed * Time.deltaTime;
        if (step.sqrMagnitude > dir.sqrMagnitude) step = dir;

        Vector3 newNavPos = navPos + step;
        // Stick to the NavMesh surface height using a small radius so it never snaps through a wall
        if (NavMesh.SamplePosition(newNavPos, out NavMeshHit hit, 1.5f, NavMesh.AllAreas))
            newNavPos = hit.position;

        desiredPosition = newNavPos + Vector3.up * agent.baseOffset;
        agent.nextPosition = newNavPos;
        FaceDirection(dir);
        return true;
    }

    // Moves straight toward target at constant height, sliding along walls without clipping through them.
    bool MoveDirect(Vector3 target, float speed)
    {
        Vector3 dir = target - desiredPosition;
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.01f) return false;
        dir.Normalize();

        float stepLen = speed * Time.deltaTime;
        Vector3 move = dir * stepLen;

        if (WouldHitWall(desiredPosition, dir, stepLen, out Vector3 wallNormal))
        {
            // Try sliding along the wall, then steering left/right around door frames
            Vector3 slide = Vector3.ProjectOnPlane(dir, wallNormal);
            slide.y = 0f;
            Vector3[] options =
            {
                slide.sqrMagnitude > 0.01f ? slide.normalized : Vector3.zero,
                Quaternion.Euler(0f, 45f, 0f) * dir,
                Quaternion.Euler(0f, -45f, 0f) * dir,
                Quaternion.Euler(0f, 75f, 0f) * dir,
                Quaternion.Euler(0f, -75f, 0f) * dir,
            };

            bool found = false;
            foreach (Vector3 opt in options)
            {
                if (opt == Vector3.zero) continue;
                if (!WouldHitWall(desiredPosition, opt, stepLen, out _))
                {
                    move = opt * stepLen;
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                FaceDirection(dir);
                return false;
            }
        }

        desiredPosition += move;
        FaceDirection(dir);

        // Re-sync the NavMeshAgent if we're over NavMesh again.
        if (NavMesh.SamplePosition(FeetPosition(desiredPosition), out NavMeshHit hit, 2f, NavMesh.AllAreas))
        {
            if (!agent.isOnNavMesh) agent.Warp(hit.position);
            else agent.nextPosition = hit.position;
        }
        return true;
    }

    // Waist-height raycast check for direct movement so Granny doesn't walk through solid walls
    // while still fitting cleanly under doorway headers and over floor steps.
    bool WouldHitWall(Vector3 fromPos, Vector3 dir, float stepDist, out Vector3 normal)
    {
        normal = Vector3.zero;
        Vector3 feet = FeetPosition(fromPos);

        const float bodyClearance = 0.75f;
        float checkDist = stepDist + bodyClearance;
        Vector3 origin = feet + Vector3.up * 3.8f;

        float best = float.MaxValue;
        RaycastHit[] hits = Physics.RaycastAll(origin, dir, checkDist, ~0, QueryTriggerInteraction.Ignore);
        foreach (RaycastHit hit in hits)
        {
            if (hit.collider == null) continue;
            Transform t = hit.collider.transform;
            if (t == transform || t.IsChildOf(transform)) continue;
            if (player != null && (t == player || t.IsChildOf(player))) continue;
            if (hit.collider.CompareTag("Key")) continue;
            if (Mathf.Abs(hit.normal.y) > 0.5f) continue; // ignore floors, ramps, and ceilings

            if (hit.distance < best)
            {
                best = hit.distance;
                normal = hit.normal;
            }
        }
        return best < float.MaxValue;
    }

    void FaceDirection(Vector3 dir)
    {
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.0001f) return;
        desiredRotation = Quaternion.Slerp(desiredRotation, Quaternion.LookRotation(dir), 14f * Time.deltaTime);
    }

    void GoToNextWanderPoint()
    {
        if (wanderPoints == null || wanderPoints.Length == 0 || !agent.isOnNavMesh) return;

        Vector3 feet = FeetPosition(desiredPosition);
        if (NavMesh.SamplePosition(feet, out NavMeshHit startHit, 10f, NavMesh.AllAreas))
            feet = startHit.position;

        int count = wanderPoints.Length;

        // Smart hunt bias: frequently prefer reachable waypoints closer to the player's general region
        // (increases as player collects more keys) without repeating the last visited waypoint
        float effectiveHuntBias = Mathf.Clamp01(huntPatrolBias + alertLevel * 0.15f);
        bool huntTowardPlayer = player != null && Random.value < effectiveHuntBias;

        int bestIdx = -1;
        float bestScore = float.MaxValue;
        NavMeshPath bestPath = null;
        int startIndex = Random.Range(0, count);

        for (int i = 0; i < count; i++)
        {
            int idx = (startIndex + i) % count;
            if (idx == currentWanderIndex || idx == lastWanderIndex) continue;

            Transform wp = wanderPoints[idx];
            if (wp == null) continue;
            if (FlatDistance(desiredPosition, wp.position) < 5f) continue;

            // Project waypoint onto NavMesh first (waypoints under ALLpoints sit several units above the floor!)
            if (!NavMesh.SamplePosition(wp.position, out NavMeshHit wpHit, 15f, NavMesh.AllAreas))
                continue;

            NavMeshPath candidatePath = new NavMeshPath();
            if (NavMesh.CalculatePath(feet, wpHit.position, NavMesh.AllAreas, candidatePath)
                && candidatePath.status == NavMeshPathStatus.PathComplete
                && candidatePath.corners.Length >= 2)
            {
                if (!huntTowardPlayer)
                {
                    lastWanderIndex = currentWanderIndex;
                    currentWanderIndex = idx;
                    agent.SetPath(candidatePath);
                    ResetStuckTracker();
                    return;
                }

                float distToPlayer = FlatDistance(wpHit.position, player.position);
                if (distToPlayer < bestScore)
                {
                    bestScore = distToPlayer;
                    bestIdx = idx;
                    bestPath = candidatePath;
                }
            }
        }

        if (bestIdx >= 0 && bestPath != null)
        {
            lastWanderIndex = currentWanderIndex;
            currentWanderIndex = bestIdx;
            agent.SetPath(bestPath);
            ResetStuckTracker();
            return;
        }

        // Fallback if no complete waypoint path was found: sample a reachable NavMesh point at least 6 units away
        for (int attempt = 0; attempt < 12; attempt++)
        {
            Vector3 randomOffset = Random.insideUnitSphere * 35f;
            randomOffset.y = 0f;
            if (NavMesh.SamplePosition(feet + randomOffset, out NavMeshHit hit, 15f, NavMesh.AllAreas)
                && FlatDistance(feet, hit.position) >= 6f
                && NavMesh.CalculatePath(feet, hit.position, NavMesh.AllAreas, reusablePath)
                && reusablePath.status == NavMeshPathStatus.PathComplete
                && reusablePath.corners.Length >= 2)
            {
                agent.SetPath(reusablePath);
                ResetStuckTracker();
                return;
            }
        }
    }

    public void OnKeyCollected(int keysCollected, Vector3 keyPos)
    {
        alertLevel = keysCollected;
        float mult = 1f + alertLevel * difficultyScalePerKey;
        wanderSpeed = baseWanderSpeed * mult;
        chaseSpeed = baseChaseSpeed * mult;
        viewRadius = baseViewRadius * mult;
        footstepHearingRadius = baseHearingRadius * (1f + alertLevel * 0.2f);

        // Immediately rush toward the sound of the picked-up key
        investigateTarget = keyPos;
        if (state != State.Chase && state != State.Attack)
            ChangeState(State.Investigate);

        if (debugLogs)
            Debug.Log($"[GrannyAI] Enraged (level {alertLevel})! chaseSpeed={chaseSpeed:F1}, hearing={footstepHearingRadius:F1}");
    }

    // ---------------------------------------------------------------- HELPERS

    void ChangeState(State newState)
    {
        if (state == newState) return;
        state = newState;
        ResetStuckTracker();
        if (debugLogs)
            Debug.Log($"[GrannyAI] State -> {newState} | dist={(player ? FlatDistance(transform.position, player.position).ToString("F1") : "N/A")}");
    }

    void PlayAnim(string stateName)
    {
        if (animator != null && animator.enabled && animator.runtimeAnimatorController != null)
        {
            int hash = Animator.StringToHash(stateName);
            if (animator.HasState(0, hash) && animator.GetCurrentAnimatorStateInfo(0).shortNameHash != hash)
                animator.Play(hash);
        }
    }

    Vector3 FeetPosition(Vector3 transformPos)
    {
        return transformPos - Vector3.up * agent.baseOffset;
    }

    static float FlatDistance(Vector3 a, Vector3 b)
    {
        a.y = 0f; b.y = 0f;
        return Vector3.Distance(a, b);
    }

    bool PlayerInSight()
    {
        if (player == null) return false;

        Vector3 origin = transform.position + Vector3.up * 0.5f;
        CharacterController cc = player.GetComponent<CharacterController>();
        Vector3 target = cc != null ? player.TransformPoint(cc.center) : player.position + Vector3.up;

        Vector3 toPlayer = target - origin;
        float dist = toPlayer.magnitude;
        if (dist > viewRadius) return false;
        if (dist < 0.01f) return true;

        Vector3 dir = toPlayer / dist;
        Vector3 flatDir = new Vector3(dir.x, 0f, dir.z);
        float angle = Vector3.Angle(transform.forward, flatDir);
        bool inCone = viewAngle >= 360f || angle <= viewAngle * 0.5f || dist <= viewRadius * 0.4f;
        if (!inCone) return false;

        RaycastHit[] hits = Physics.RaycastAll(origin, dir, dist, ~0, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        Debug.DrawRay(origin, dir * dist, Color.red);

        foreach (RaycastHit h in hits)
        {
            if (h.collider == null) continue;
            Transform t = h.collider.transform;
            if (t == transform || t.IsChildOf(transform)) continue;   // ignore Granny herself
            return t == player || t.IsChildOf(player);               // first real hit decides
        }
        return true;
    }

    public void HearSound(Vector3 soundPosition)
    {
        if (Vector3.Distance(transform.position, soundPosition) > soundReactionRadius) return;
        if (state == State.Chase || state == State.Attack) return;
        investigateTarget = soundPosition;
        ChangeState(State.Investigate);
    }

    IEnumerator AttackPlayer()
    {
        PlayAnim("Attack");
        yield return new WaitForSeconds(0.28f);

        if (player != null && FlatDistance(transform.position, player.position) <= attackDistance + 2.2f)
            PlayerCaught();
        else
            ChangeState(State.Chase);
    }

    void PlayerCaught()
    {
        playerCaught = true;
        PlayAnim("Attack");
        if (GameOverManager.Instance != null)
            GameOverManager.Instance.TriggerGameOver();
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(transform.position, viewRadius);
        Gizmos.color = Color.cyan;
        Gizmos.DrawWireSphere(transform.position, soundReactionRadius);
    }
}
