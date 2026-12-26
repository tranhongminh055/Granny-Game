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

    [Header("Debug")]
    public bool debugLogs = true;

    private enum State { Wander, Investigate, Chase, Attack }
    private State state = State.Wander;

    private int currentWanderIndex = 0;
    private Vector3 investigateTarget;
    private float investigateTimer = 0f;
    private float lastSeenTime = -999f;
    private Vector3 lastKnownPlayerPos;
    private bool isAttacking = false;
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

        // We move the Transform ourselves in LateUpdate.
        agent.updatePosition = false;
        agent.updateRotation = false;
        agent.radius = Mathf.Min(agent.radius, 1.2f);
        agent.angularSpeed = 360f;
        agent.acceleration = 40f;
        agent.autoBraking = false;
        agent.stoppingDistance = 0.5f;
        agent.speed = wanderSpeed;

        desiredPosition = transform.position;
        desiredRotation = transform.rotation;
        lastProgressPos = desiredPosition;
        reusablePath = new NavMeshPath();
    }

    void Start()
    {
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

        bool sees = PlayerInSight();
        float dist = FlatDistance(transform.position, player.position);

        if (sees)
        {
            lastSeenTime = Time.time;
            lastKnownPlayerPos = player.position;
            if (state != State.Chase && state != State.Attack)
                ChangeState(State.Chase);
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
        }

        PlayAnim(moved ? "Walk" : "Idle");
    }

    void DoInvestigate()
    {
        agent.speed = wanderSpeed;
        if (!agent.isOnNavMesh)
        {
            SnapAgentToNavMesh();
            ChangeState(State.Wander);
            GoToNextWanderPoint();
            return;
        }

        if ((agent.destination - investigateTarget).sqrMagnitude > 1f)
            agent.SetDestination(investigateTarget);

        bool moved = MoveAlongAgentPath(wanderSpeed);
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

        // 1) Use NavMesh only if its path really ends where Granny can attack from
        //    (Granny may stand on a small, disconnected NavMesh island).
        if (agent.isOnNavMesh && Time.time >= directChaseUntil)
        {
            agent.speed = chaseSpeed;
            agent.SetDestination(player.position);

            if (!agent.pathPending && agent.hasPath && agent.path.corners.Length >= 2)
            {
                Vector3 pathEnd = agent.path.corners[agent.path.corners.Length - 1];
                bool reachesPlayer = agent.pathStatus == NavMeshPathStatus.PathComplete
                                     && FlatDistance(pathEnd, player.position) <= attackDistance + 0.5f;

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

        // 2) Fallback: go straight at the player (visible) or their last known position
        if (!moved)
        {
            Vector3 target = sees ? player.position : lastKnownPlayerPos;
            moved = MoveDirect(target, chaseSpeed);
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
        // Stick to the NavMesh surface height, keeping the agent's base offset.
        if (NavMesh.SamplePosition(newNavPos, out NavMeshHit hit, 5f, NavMesh.AllAreas))
            newNavPos = hit.position;

        desiredPosition = newNavPos + Vector3.up * agent.baseOffset;
        agent.nextPosition = newNavPos;
        FaceDirection(dir);
        return true;
    }

    // Moves straight toward target at constant height, sliding along walls.
    bool MoveDirect(Vector3 target, float speed)
    {
        Vector3 dir = target - desiredPosition;
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.01f) return false;
        dir.Normalize();

        float stepLen = speed * Time.deltaTime;
        Vector3 move = dir * stepLen;

        if (IsBlocked(desiredPosition, dir, stepLen, out Vector3 wallNormal))
        {
            // Try sliding along the wall, then steering left/right around door frames
            Vector3 slide = Vector3.ProjectOnPlane(dir, wallNormal);
            slide.y = 0f;
            Vector3[] options =
            {
                slide.sqrMagnitude > 0.01f ? slide.normalized : Vector3.zero,
                Quaternion.Euler(0f, 45f, 0f) * dir,
                Quaternion.Euler(0f, -45f, 0f) * dir,
                Quaternion.Euler(0f, 80f, 0f) * dir,
                Quaternion.Euler(0f, -80f, 0f) * dir,
            };

            bool found = false;
            foreach (Vector3 opt in options)
            {
                if (opt == Vector3.zero) continue;
                if (!IsBlocked(desiredPosition, opt, stepLen, out _))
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
        if (NavMesh.SamplePosition(FeetPosition(desiredPosition), out NavMeshHit hit, 3f, NavMesh.AllAreas))
        {
            if (!agent.isOnNavMesh) agent.Warp(hit.position);
            else agent.nextPosition = hit.position;
        }
        return true;
    }

    // Sphere-casts at body height, ignoring Granny's and the player's colliders.
    bool IsBlocked(Vector3 from, Vector3 dir, float distance, out Vector3 normal)
    {
        normal = Vector3.zero;
        const float radius = 0.6f;
        RaycastHit[] hits = Physics.SphereCastAll(from, radius, dir, distance + 0.3f, ~0, QueryTriggerInteraction.Ignore);
        float best = float.MaxValue;
        foreach (RaycastHit h in hits)
        {
            if (h.collider == null) continue;
            Transform t = h.collider.transform;
            if (t == transform || t.IsChildOf(transform)) continue;
            if (player != null && (t == player || t.IsChildOf(player))) continue;
            if (h.distance <= 0f) continue; // already overlapping (e.g. floor) -> ignore
            if (Vector3.Dot(h.normal, Vector3.up) > 0.7f) continue; // floor-like surface
            if (h.distance < best) { best = h.distance; normal = h.normal; }
        }
        return best < float.MaxValue;
    }

    void FaceDirection(Vector3 dir)
    {
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.0001f) return;
        desiredRotation = Quaternion.Slerp(desiredRotation, Quaternion.LookRotation(dir), 10f * Time.deltaTime);
    }

    void GoToNextWanderPoint()
    {
        if (wanderPoints == null || wanderPoints.Length == 0 || !agent.isOnNavMesh) return;

        Vector3 feet = FeetPosition(desiredPosition);
        int count = wanderPoints.Length;
        int startIndex = Random.Range(0, count);

        // Pick a waypoint that is actually reachable (PathComplete) and not right next to Granny
        for (int i = 0; i < count; i++)
        {
            int idx = (startIndex + i) % count;
            Transform wp = wanderPoints[idx];
            if (wp == null) continue;
            if (FlatDistance(desiredPosition, wp.position) < 4f) continue;

            if (NavMesh.CalculatePath(feet, wp.position, NavMesh.AllAreas, reusablePath)
                && reusablePath.status == NavMeshPathStatus.PathComplete
                && reusablePath.corners.Length >= 2)
            {
                currentWanderIndex = idx;
                agent.SetPath(reusablePath);
                ResetStuckTracker();
                return;
            }
        }

        // Fallback if no complete waypoint path was found: sample a reachable NavMesh point at least 6 units away
        for (int attempt = 0; attempt < 10; attempt++)
        {
            Vector3 randomOffset = Random.insideUnitSphere * 30f;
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

    // ---------------------------------------------------------------- HELPERS

    void ChangeState(State newState)
    {
        if (state == newState) return;
        state = newState;
        isAttacking = false;
        investigateTimer = 0f;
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
        isAttacking = true;
        PlayAnim("Attack");
        yield return new WaitForSeconds(0.4f);

        if (player != null && FlatDistance(transform.position, player.position) <= attackDistance + 2f)
            PlayerCaught();
        else
            ChangeState(State.Chase);

        isAttacking = false;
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
