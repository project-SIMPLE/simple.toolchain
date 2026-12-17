using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Simulation;

public class SimulationManager : MonoBehaviour
{
    [SerializeField] protected InputActionReference primaryRightHandButton = null;

    [Header("Base GameObjects")]
    [SerializeField] protected GameObject player;
    [SerializeField] protected GameObject Ground;

    [Header("Performance")]
    [Tooltip("Reuse despawned dynamic prefab GameObjects instead of calling Instantiate/Destroy each simulation step.")]
    [SerializeField] protected bool enableAgentPooling = true;


    // optional: define a scale between GAMA and Unity for the location given
    [Header("Coordinate conversion parameters")]
    protected float GamaCRSCoefX = 1.0f;
    protected float GamaCRSCoefY = 1.0f;
    protected float GamaCRSCoefZ = 1.0f;
    protected float GamaCRSOffsetX = 0.0f;
    protected float GamaCRSOffsetY = 0.0f;


    protected Transform XROrigin;
   
    // Z offset and scale
     protected float GamaCRSOffsetZ = 0.0f;

    protected List<GameObject> toFollow;

    XRInteractionManager interactionManager;

    // ################################ EVENTS ################################
    // called when the current game state changes
    public static event Action<GameState> OnGameStateChanged;
    // called when the game is restarted
    public static event Action OnGameRestarted;
    // called when a non-standard custom JSON message arrives from GAMA
    public static event Action<string> OnCustomMessageReceived;
    // called after a WorldJSONInfo packet is processed (init or dynamic tick)
    public static event Action<WorldJSONInfo> OnWorldDataProcessed;
    // called when GAMA connection parameters (precision, speed, world size) are received
    public static event Action<ConnectionParameter> OnParametersReceived;
    // called when a dynamic or static agent GameObject is spawned / acquired
    public static event Action<GameObject, PropertiesGAMA> OnAgentSpawned;
    // called right before a dynamic agent GameObject is returned to pool or destroyed
    public static event Action<GameObject> OnAgentDespawned;
    // called on XRI agent interactions (in addition to virtual overrides)
    public static event Action<HoverEnterEventArgs> OnAgentHoverEntered;
    public static event Action<HoverExitEventArgs> OnAgentHoverExited;
    public static event Action<SelectEnterEventArgs> OnAgentSelected;
    // called when primaryRightHandButton is triggered
    public static event Action OnMainButtonTriggered;
    // called when GAMA enables or disables player movement
    public static event Action<bool> OnPlayerMovementToggled;
    // ########################################################################

    protected Dictionary<string, List<object>> geometryMap;
    protected Dictionary<string, PropertiesGAMA> propertyMap = null;

    protected List<GameObject> SelectedObjects;


    protected bool handleGeometriesRequested;
    protected bool handleGroundParametersRequested;

    protected CoordinateConverter converter;
    protected PolygonGenerator polyGen;
    protected ConnectionParameter parameters;
    protected AllProperties propertiesGAMA;
    protected WorldJSONInfo infoWorld;
    protected AnimationInfo infoAnimation = null;
    protected GameState currentState;

    public static SimulationManager Instance = null;


    //allows to define the minimal time between two interactions
    protected float timeWithoutInteraction = 1.0f; //in second

    protected float remainingTime = 0.0f;


    protected bool sendMessageToReactivatePositionSent = false;

    protected float maxTimePing = 1.0f;
    protected float currentTimePing = 0.0f;

    protected List<GameObject> toDelete;

    protected bool readyToSendPosition = false;

    protected bool readyToSendPositionInit = true;

    protected float TimeSendPosition = 0.05f;
    protected float TimeSendPositionAfterMoving = 1.0f;
    protected float TimerSendPosition = 0.0f;

    protected List<GameObject> locomotion;
    protected MoveHorizontal mh = null;
    protected MoveVertical mv = null;

    protected DEMData data;
    protected DEMDataLoc dataLoc;
    protected TeleoportAreaInfo dataTeleport;
    protected WallInfo dataWall;
    protected EnableMoveInfo enableMove;

    private readonly Queue<DEMData> pendingDemUpdates = new Queue<DEMData>();
    private readonly Queue<DEMDataLoc> pendingDemLocUpdates = new Queue<DEMDataLoc>();
    private readonly Queue<TeleoportAreaInfo> pendingTeleportUpdates = new Queue<TeleoportAreaInfo>();
    private readonly Queue<WallInfo> pendingWallUpdates = new Queue<WallInfo>();
    private readonly Queue<EnableMoveInfo> pendingEnableMoveUpdates = new Queue<EnableMoveInfo>();
    private readonly Queue<AnimationInfo> pendingAnimationUpdates = new Queue<AnimationInfo>();
    private bool isSubscribedToConnection = false;
    private Transform wallsRoot = null;
    private Transform poolRoot = null;
    private Camera cachedMainCamera = null;
    private IGamaPlayerController gamaPlayerController = null;

    // Performance caches (zero-GC hot paths)
    private readonly Dictionary<string, Queue<GameObject>> prefabPools = new Dictionary<string, Queue<GameObject>>();
    private readonly Dictionary<GameObject, Animator> animatorCache = new Dictionary<GameObject, Animator>();
    private readonly HashSet<GameObject> toFollowSet = new HashSet<GameObject>();
    private readonly Dictionary<string, string> playerPositionArgs = new Dictionary<string, string>(5)
    {
        { "id", string.Empty },
        { "x", "0" },
        { "y", "0" },
        { "z", "0" },
        { "angle", "0" }
    };
    private readonly Dictionary<string, string> followArgs = new Dictionary<string, string>(3)
    {
        { "ids", string.Empty },
        { "points", string.Empty },
        { "sep", string.Empty }
    };
    private readonly StringBuilder followNamesBuilder = new StringBuilder(256);
    private readonly StringBuilder followPointsBuilder = new StringBuilder(512);
    private readonly List<Collider> scratchColliders = new List<Collider>(8);

    private static readonly int[] ColorPropertyIds =
    {
        Shader.PropertyToID("_BaseColor"),
        Shader.PropertyToID("_Color"),
        Shader.PropertyToID("_MainColor"),
        Shader.PropertyToID("Color"),
        Shader.PropertyToID("BaseColor")
    };
    private static MaterialPropertyBlock sharedColorBlock = null;
    private static readonly List<Renderer> ScratchRenderers = new List<Renderer>(16);


    protected float TimeSendInit = 0.5f;
    protected float TimerSendInit ;

    //Cache
    Dictionary<string, string> connectionID = new Dictionary<string, string>();
    HashSet<string> toRemove = new HashSet<string>();

    bool hasSimulator ;

    // ############################################ UNITY FUNCTIONS ############################################
    void Awake()
    {
        hasSimulator = UnityEngine.Object.FindFirstObjectByType<XRDeviceSimulator>() != null;
        string id = ConnectionManager.Instance != null
            ? ConnectionManager.Instance.GetConnectionId()
            : StaticInformation.getId();
        connectionID["id"] = id;
        Debug.Log("Simulation Manager");
        Instance = this;
        SelectedObjects = new List<GameObject>();

        locomotion = new List<GameObject>(GameObject.FindGameObjectsWithTag("locomotion"));
        if (player != null)
        {
            mh = player.GetComponentInChildren<MoveHorizontal>();
            mv = player.GetComponentInChildren<MoveVertical>();
            gamaPlayerController = player.GetComponentInChildren<IGamaPlayerController>();
            XROrigin = player.transform;
        }
        cachedMainCamera = Camera.main;
        playerMovement(false);
        toFollow = new List<GameObject>();
    }

    private void SubscribeToConnectionEvents()
    {
        if (isSubscribedToConnection) return;

        if (ConnectionManager.Instance != null)
        {
            ConnectionManager.Instance.OnServerMessageReceived += HandleServerMessageReceived;
            ConnectionManager.Instance.OnConnectionAttempted += HandleConnectionAttempted;
            ConnectionManager.Instance.OnConnectionStateChanged += HandleConnectionStateChanged;
            isSubscribedToConnection = true;
            Debug.Log("SimulationManager: Subscribed to ConnectionManager events");
        }
        else
        {
            Debug.LogWarning("SimulationManager: No ConnectionManager instance found yet");
        }
    }

    private void UnsubscribeFromConnectionEvents()
    {
        if (!isSubscribedToConnection) return;

        if (ConnectionManager.Instance != null)
        {
            ConnectionManager.Instance.OnServerMessageReceived -= HandleServerMessageReceived;
            ConnectionManager.Instance.OnConnectionAttempted -= HandleConnectionAttempted;
            ConnectionManager.Instance.OnConnectionStateChanged -= HandleConnectionStateChanged;
        }
        isSubscribedToConnection = false;
    }

    void OnEnable()
    {
        SubscribeToConnectionEvents();
    }

    void OnDisable()
    {
        Debug.Log("SimulationManager: OnDisable");
        UnsubscribeFromConnectionEvents();
    }

    void OnDestroy()
    {
        UnsubscribeFromConnectionEvents();
        prefabPools.Clear();
        animatorCache.Clear();
        toFollowSet.Clear();
        Debug.Log("SimulationManager: OnDestroy");
    }

    void Start()
    {
        geometryMap = new Dictionary<string, List<object>>();
        handleGeometriesRequested = false;
        handleGroundParametersRequested = false;
        SubscribeToConnectionEvents();
    }

    private void ProcessSimulationTick()
    {
        if (sendMessageToReactivatePositionSent && ConnectionManager.Instance != null)
        {
            ConnectionManager.Instance.SendExecutableAsk("player_position_updated", connectionID);
            sendMessageToReactivatePositionSent = false;
        }

        if (handleGroundParametersRequested)
        {
            InitGroundParameters();
            handleGroundParametersRequested = false;
        }

        if (handleGeometriesRequested && infoWorld != null && infoWorld.isInit)
        {
            sendMessageToReactivatePositionSent = true;
            GenerateGeometries(true, null);
            handleGeometriesRequested = false;
            UpdateGameState(GameState.GAME);
        }

        if (infoWorld != null && !infoWorld.isInit && IsGameState(GameState.LOADING_DATA))
        {
            infoWorld = null;
        }

        if (converter != null)
        {
            while (pendingDemUpdates.Count > 0)
            {
                data = pendingDemUpdates.Dequeue();
                manageUpdateTerrain();
            }
            while (pendingDemLocUpdates.Count > 0)
            {
                dataLoc = pendingDemLocUpdates.Dequeue();
                manageSetValueTerrain();
            }
            while (pendingTeleportUpdates.Count > 0)
            {
                dataTeleport = pendingTeleportUpdates.Dequeue();
                manageTeleportationArea();
            }
            while (pendingWallUpdates.Count > 0)
            {
                dataWall = pendingWallUpdates.Dequeue();
                manageWalls();
            }
        }

        while (pendingEnableMoveUpdates.Count > 0)
        {
            enableMove = pendingEnableMoveUpdates.Dequeue();
            playerMovement(enableMove.enableMove);
            enableMove = null;
        }

        while (pendingAnimationUpdates.Count > 0)
        {
            infoAnimation = pendingAnimationUpdates.Dequeue();
            updateAnimation();
            infoAnimation = null;
        }

        if (IsGameState(GameState.LOADING_DATA))
        {
            if (TimerSendInit > 0)
                TimerSendInit -= Time.deltaTime;
            if (TimerSendInit <= 0 && ConnectionManager.Instance != null)
            {
                TimerSendInit = TimeSendInit;
                ConnectionManager.Instance.SendExecutableAsk("send_init_data", connectionID);
            }
        }

        if (IsGameState(GameState.GAME))
        {
            if ((readyToSendPosition && TimerSendPosition <= 0.0f) || readyToSendPositionInit)
                UpdatePlayerPosition();
            UpdateGameToFollowPosition();
            if (infoWorld != null && !infoWorld.isInit)
                UpdateAgentsList();
        }
    }

    private void Update()
    {
        if (remainingTime > 0)
            remainingTime -= Time.deltaTime;
        if (TimerSendPosition > 0)
        {
            TimerSendPosition -= Time.deltaTime;
        }
        if (currentTimePing > 0)
        {
            currentTimePing -= Time.deltaTime;
            if (currentTimePing <= 0 && ConnectionManager.Instance != null)
            {
                Debug.Log("Try to reconnect to the server");
                ConnectionManager.Instance.Reconnect();
            }
        }

        // Run GAMA world synchronization once per rendered frame instead of FixedUpdate
        // to avoid multi-step physics catch-up spikes on standalone VR headsets.
        ProcessSimulationTick();

        if (primaryRightHandButton != null && primaryRightHandButton.action != null && primaryRightHandButton.action.triggered)
        {
            TriggerMainButton();
            OnMainButtonTriggered?.Invoke();
        }

        OtherUpdate();
    }


    

    private void updateAnimation()
    {
        if (infoAnimation == null || infoAnimation.names == null) return;

        foreach (String n in infoAnimation.names)
        {
            if (!geometryMap.TryGetValue(n, out List<object> o)) continue;
            if (o == null || o.Count == 0) continue;

            GameObject obj = (GameObject)o[0];
            if (obj == null) continue;

            if (!animatorCache.TryGetValue(obj, out Animator m_animator))
            {
                m_animator = obj.GetComponent<Animator>();
                if (m_animator == null)
                {
                    m_animator = obj.GetComponentInChildren<Animator>();
                }
                animatorCache[obj] = m_animator;
            }

            if (m_animator != null)
            {
                if (infoAnimation.parameters != null)
                {
                    foreach (ParameterVal p in infoAnimation.parameters)
                    {
                        if (p.type.Equals("int"))
                            m_animator.SetInteger(p.key, p.intVal);
                        else if (p.type.Equals("float"))
                            m_animator.SetFloat(p.key, p.floatVal);
                        else if (p.type.Equals("bool"))
                            m_animator.SetBool(p.key, p.boolVal);
                    }
                }
                if (infoAnimation.triggers != null)
                {
                    foreach (String t in infoAnimation.triggers)
                    {
                        m_animator.SetTrigger(t);
                    }
                }
            }
        }
    }
    private void manageTeleportationArea()
    {
        if (polyGen == null)
        {
            polyGen = PolygonGenerator.GetInstance();
            polyGen.Init(converter);
        }
        UnityEngine.XR.Interaction.Toolkit.Locomotion.Teleportation.TeleportationArea ta = null;
        GameObject[] objs = GameObject.FindGameObjectsWithTag("Teleportation");
        foreach (GameObject o in objs)
        {
            if (o.name.Equals(dataTeleport.teleportId))
            {
                ta = o.GetComponent<UnityEngine.XR.Interaction.Toolkit.Locomotion.Teleportation.TeleportationArea>();
                if (ta != null)
                {
                    foreach (Collider col in ta.colliders)
                    {
                        if (col != null)
                            GameObject.Destroy(col.gameObject);
                    }
                    ta.colliders.Clear();
                }
                break;
                
            }
        }
        if (ta == null)
        {
            GameObject prefabObj = Resources.Load("Prefabs/Player/TeleportAreaRaw") as GameObject;
            GameObject obj = Instantiate(prefabObj);
           
            ta = obj.GetComponent<UnityEngine.XR.Interaction.Toolkit.Locomotion.Teleportation.TeleportationArea>();
            obj.name = dataTeleport.teleportId;
            obj.tag = "Teleportation";
        }
        
      
        for (int i = 0; i < dataTeleport.pointsGeom.Count; i++)
        {
            List<int> pt = dataTeleport.pointsGeom[i].c;
            float YoffSet = (0.0f + dataTeleport.offsetYGeom[i]) / (0.0f + parameters.precision);

            PropertiesGAMA prop = new PropertiesGAMA();
            prop.id = dataTeleport.teleportId + "_"+ i;
            prop.hasCollider = true;
            prop.isInteractable = false; 
            prop.isGrabable = false;
            prop.hasPrefab = false;
            prop.visible = true;
            prop.is3D = true;
            prop.height = dataTeleport.height;
            prop.toFollow = false;

            GameObject obj = polyGen.GeneratePolygons(false, prop.id, pt.ToArray(), prop, parameters.precision);

            obj.transform.position = new Vector3(obj.transform.position.x, obj.transform.position.y + YoffSet, obj.transform.position.z);
            MeshCollider mc = obj.AddComponent<MeshCollider>();
            MeshFilter mf = obj.GetComponent<MeshFilter>();
            mc.sharedMesh = mf != null && mf.sharedMesh != null ? mf.sharedMesh : polyGen.bottomMesh;
            obj.transform.parent = ta.gameObject.transform;
            ta.colliders.Add(mc);
           

        }
        //to take into account the new colliders
        ta.enabled = false;
        ta.enabled = true;

        dataTeleport = null;
    }

    private void manageWalls()
    {
       
       if (polyGen == null)
        {
            polyGen = PolygonGenerator.GetInstance();
            polyGen.Init(converter);
        }

        if (wallsRoot == null)
        {
            wallsRoot = new GameObject("Walls").transform;
        }

        GameObject[] objs = GameObject.FindGameObjectsWithTag("InvisibleWall");
        foreach (GameObject o in objs)
        {
            if (o.name.Equals(dataWall.wallId))
                GameObject.Destroy(o);
        }

        for (int i = 0; i < dataWall.pointsGeom.Count; i++)
        {
            List<int> pt = dataWall.pointsGeom[i].c;
            float YoffSet = (0.0f + dataWall.offsetYGeom[i]) / (0.0f + parameters.precision);

            PropertiesGAMA prop = new PropertiesGAMA();
            prop.id = dataWall.wallId;
            prop.hasCollider = true;
            prop.tag = "InvisibleWall";
            prop.isInteractable = false;
            prop.isGrabable = false;
            prop.hasPrefab = false;
            prop.visible = false;
            prop.height = dataWall.height;
            prop.is3D = true;
            prop.toFollow = false;

            GameObject obj = polyGen.GeneratePolygons(false, dataWall.wallId, pt.ToArray(), prop, parameters.precision);

            obj.transform.position = new Vector3(obj.transform.position.x, obj.transform.position.y + YoffSet, obj.transform.position.z);
            obj.transform.parent = wallsRoot;
            obj.tag = "InvisibleWall";
            MeshCollider mc = obj.AddComponent<MeshCollider>();
            MeshFilter mf = obj.GetComponent<MeshFilter>();
            mc.sharedMesh = mf != null && mf.sharedMesh != null ? mf.sharedMesh : polyGen.surroundMesh;
        }

        dataWall = null;
    }


    private void manageSetValueTerrain()
    {
        Terrain[] terrains = Terrain.activeTerrains;
        if (dataLoc.rows.Count == 0) return;
        foreach (Terrain t in terrains)
        {

            if (t.name == dataLoc.id)
            {
                float valMax = t.terrainData.size.y;

                int resolution = t.terrainData.heightmapResolution;

                if (dataLoc.valMax > valMax)
                {
                    float oldV = valMax;
                    valMax = dataLoc.valMax;
                    float[,] heightsT = new float[t.terrainData.heightmapResolution, t.terrainData.heightmapResolution];
                    for (int j = 0; j < resolution; j++)
                    {
                        for (int i = 0; i < resolution; i++)
                        {
                            float v = t.terrainData.GetHeight(i, j);
                            heightsT[i, j] = v * oldV / valMax;
                        }
                    }

                    t.terrainData.SetHeights(0, 0, heightsT);
                }
                float[,] heights = new float[dataLoc.rows[0].h.Count, dataLoc.rows.Count];
                int x = 1;
                foreach (Row r in dataLoc.rows)
                {
                   int y = 0;
                   foreach (int v in r.h)
                   {
                        heights[dataLoc.rows.Count - x, y] = ((v + 0.0f) / (valMax + 0.0f));
                        y++;
                   }
                   x++;
                }

                t.terrainData.SetHeights(dataLoc.indexX, resolution - 1 - dataLoc.indexY, heights);
                break;
            }
        }
        dataLoc = null;
    }

    private void manageUpdateTerrain()
    {
        Terrain[] terrains = Terrain.activeTerrains;

        foreach (Terrain t in terrains)
        {

            if (t.name == data.id)
            {
                t.gameObject.transform.position = new Vector3(0, 0,-1 * data.sizeY);
                t.terrainData.size = new Vector3(data.sizeX, data.valMax, data.sizeY);
                float[,] heights = new float[t.terrainData.heightmapResolution, t.terrainData.heightmapResolution];
                int x = 1;
                foreach (Row r in data.rows)
                {
                    int y = 0;
                    foreach (int v in r.h)
                    {
                        heights[data.rows.Count - x, y] = ((v + 0.0f) / (data.valMax + 0.0f));

                        y++;
                    }
                    x++;
                }
                t.terrainData.SetHeights(0, 0, heights);

                break;
            }
        }
        data = null;
    }
    

    void playerMovement(Boolean active)
    {
        if (gamaPlayerController != null)
        {
            gamaPlayerController.SetMovementEnabled(active);
        }

        if (locomotion != null)
        {
            foreach (GameObject loc in locomotion)
            {
                if (loc != null) loc.SetActive(active);
            }
        }
        if (mh != null)
        {
            mh.enabled = active;
        }
        if (mv != null)
        {
            mv.enabled = active;
        }
        readyToSendPositionInit = active;
        OnPlayerMovementToggled?.Invoke(active);
    }


    void GenerateGeometries(bool initGame, HashSet<string> toRemove)
    {


        if (infoWorld.position != null && infoWorld.position.Count > 1 && (initGame || !sendMessageToReactivatePositionSent))
        {
            Vector3 pos = converter.fromGAMACRS(infoWorld.position[0], infoWorld.position[1], infoWorld.position[2]);
            XROrigin.localPosition = pos;
            sendMessageToReactivatePositionSent = true;
            readyToSendPosition = true;
            TimerSendPosition = TimeSendPositionAfterMoving;

            playerMovement(true);
        }

        if(toRemove != null) foreach (string n in infoWorld.keepNames) toRemove.Remove(n);

        int cptPrefab = 0;
        int cptGeom = 0;
     
        for (int i = 0; i < infoWorld.names.Count; i++)
        {
            string name = infoWorld.names[i];
            string propId = infoWorld.propertyID[i];
           
            PropertiesGAMA prop = propertyMap[propId];

            GameObject obj = null;
         
            if (prop.hasPrefab)
            {
                if (initGame || !geometryMap.ContainsKey(name))
                {
                    obj = instantiatePrefab(name, prop, initGame);
         
                }
                else
                {
                    List<object> o = geometryMap[name];
                    GameObject obj2 = (GameObject)o[0];
                    PropertiesGAMA p = (PropertiesGAMA)o[1];
                    if (p == prop)
                    {
                        obj = obj2;
                    }
                    else
                    {
                        geometryMap.Remove(name);
                        ReleaseOrDestroyAgent(obj2, p);
                        obj = instantiatePrefab(name, prop, initGame);
                    }

                }
                List<int> pt = infoWorld.pointsLoc[cptPrefab].c;
                if (obj != null)
                {
                    Vector3 pos = converter.fromGAMACRS(pt[0], pt[1], pt[2]);
                    pos.y += prop.yOffsetF;
                    float rot = prop.rotationCoeffF * ((0.0f + pt[3]) / parameters.precision) + prop.rotationOffsetF;
                    obj.transform.SetPositionAndRotation(pos, Quaternion.AngleAxis(rot, Vector3.up));
                }
                if (toRemove != null) toRemove.Remove(name);
                cptPrefab++;

            }
            else
            {

                if (polyGen == null)
                {
                    polyGen = PolygonGenerator.GetInstance();
                    polyGen.Init(converter);
                }

                int[] pt = infoWorld.pointsGeom[cptGeom].c.ToArray();
                float yOffset = (0.0f + infoWorld.offsetYGeom[cptGeom]) / (0.0f + parameters.precision);

                if(initGame || !geometryMap.ContainsKey(name))
                {
                    obj = polyGen.GeneratePolygons(false, name, pt, prop, parameters.precision);
                    obj.transform.position = new Vector3(obj.transform.position.x, obj.transform.position.y + yOffset, obj.transform.position.z);
                   if(prop.hasCollider)
                    {
                        MeshCollider mc = obj.AddComponent<MeshCollider>();
                        mc.sharedMesh = obj.GetComponent<MeshFilter>().sharedMesh;
                        if (prop.isGrabable) mc.convex = true;
                    }
                    instantiateGO(obj, name, prop);
                    if(!initGame) geometryMap.Add(name, new List<object> { obj, prop });
                    
                }
                else
                {
                    List<object> o = geometryMap[name];
                    GameObject obj2 = (GameObject)o[0];
                    PropertiesGAMA p = (PropertiesGAMA)o[1];
                    if (p == prop)
                    {
                        obj = obj2;
                        polyGen.UpdatePolygon(obj, pt);
                        if(prop.hasCollider) obj.GetComponent<MeshCollider>().sharedMesh = obj.GetComponent<MeshFilter>().sharedMesh;
                    }
                }
                
                if(toRemove != null) toRemove.Remove(name);
                cptGeom++;
            }


        }

       
        if (infoWorld.attributes != null && infoWorld.attributes.Count > 0)
            ManageAttributes(infoWorld.attributes);

        if (initGame)
            AdditionalInitAfterGeomLoading();

        WorldJSONInfo processedWorld = infoWorld;
        infoWorld = null;
        OnWorldDataProcessed?.Invoke(processedWorld);
    }


    bool loadedAlready = false;

    // ############################################ GAMESTATE UPDATER ############################################
    public void UpdateGameState(GameState newState)
    {

        switch (newState)
        {

            case GameState.MENU:
                Debug.Log("SimulationManager: UpdateGameState -> MENU");
                break;

            case GameState.WAITING:
                Debug.Log("SimulationManager: UpdateGameState -> WAITING");
                break;

            case GameState.LOADING_DATA:
                if (!loadedAlready)
                {
                    Debug.Log("SimulationManager: UpdateGameState -> LOADING_DATA");
                    
                        
                        ConnectionManager.Instance.SendExecutableAsk("send_init_data", connectionID);
                    
                    TimerSendInit = TimeSendInit;
                    loadedAlready = true;
                }
                break;

            case GameState.GAME:
                Debug.Log("SimulationManager: UpdateGameState -> GAME");
                loadedAlready = false;
                
                   
                    ConnectionManager.Instance.SendExecutableAsk("player_ready_to_receive_geometries", connectionID);
                
                break;

            case GameState.END:
                Debug.Log("SimulationManager: UpdateGameState -> END");
                break;

            case GameState.CRASH:
                Debug.Log("SimulationManager: UpdateGameState -> CRASH");
                break;

            default:
                Debug.Log("SimulationManager: UpdateGameState -> UNKNOWN");
                break;
        }

        currentState = newState;
        OnGameStateChanged?.Invoke(currentState);
    }



    // ############################# INITIALIZERS ####################################


    private void InitGroundParameters()
    {
        Debug.Log("GroundParameters : Beginnig ground initialization");
        if (Ground == null)
        {
            return;
        }
        Vector3 ls = converter.fromGAMACRS(parameters.world[0], parameters.world[1], 0);

        if (ls.z < 0)
            ls.z = -ls.z;
        if (ls.x < 0)
            ls.x = -ls.x;
        ls.y = Ground.transform.localScale.y;

        Ground.transform.localScale = ls;
        Vector3 ps = converter.fromGAMACRS(parameters.world[0] / 2, parameters.world[1] / 2, 0);

        Ground.transform.position = ps;
        Debug.Log("SimulationManager: Ground parameters initialized");
    }


    private void UpdateGameToFollowPosition()
    {
        if (toFollow == null || toFollow.Count == 0 || converter == null || ConnectionManager.Instance == null)
            return;

        followNamesBuilder.Clear();
        followPointsBuilder.Clear();
        string sep = ConnectionManager.Instance.GetMessageSeparator();

        for (int i = 0; i < toFollow.Count; i++)
        {
            GameObject obj = toFollow[i];
            if (obj == null) continue;

            followNamesBuilder.Append(obj.name).Append(sep);
            converter.toGAMACRS3D(obj.transform.position, out int gx, out int gy, out int gz);

            followPointsBuilder.Append(gx).Append(sep)
                .Append(gy).Append(sep)
                .Append(gz).Append(sep);
        }

        if (followNamesBuilder.Length == 0) return;

        followArgs["ids"] = followNamesBuilder.ToString();
        followArgs["points"] = followPointsBuilder.ToString();
        followArgs["sep"] = sep;

        ConnectionManager.Instance.SendExecutableAsk("move_geoms_followed", followArgs);
    }

    // ############################################ UPDATERS ############################################
    private void UpdatePlayerPosition()
    {
        if (converter == null || parameters == null || XROrigin == null || ConnectionManager.Instance == null)
            return;

        if (cachedMainCamera == null)
            cachedMainCamera = Camera.main;
        if (cachedMainCamera == null)
            return;

        Transform camTransform = cachedMainCamera.transform;
        Vector2 vF = new Vector2(camTransform.forward.x, camTransform.forward.z);
        Vector2 vR = new Vector2(transform.forward.x, transform.forward.z);
        vF.Normalize();
        vR.Normalize();
        float c = Mathf.Clamp(vF.x * vR.x + vF.y * vR.y, -1.0f, 1.0f);
        float s = vF.x * vR.y - vF.y * vR.x;
        int angle = (int)(((s > 0) ? -1.0 : 1.0) * (180.0 / Math.PI) * Math.Acos(c) * parameters.precision);

        Vector3 v = hasSimulator
            ? camTransform.localPosition + XROrigin.localPosition
            : XROrigin.localPosition;

        converter.toGAMACRS3D(v, out int gx, out int gy, out int gz);
        playerPositionArgs["id"] = ConnectionManager.Instance.GetConnectionId();
        playerPositionArgs["x"] = gx.ToString();
        playerPositionArgs["y"] = gy.ToString();
        playerPositionArgs["z"] = gz.ToString();
        playerPositionArgs["angle"] = angle.ToString();

        ConnectionManager.Instance.SendExecutableAsk("move_player_external", playerPositionArgs);

        TimerSendPosition = TimeSendPosition;
    }

    private void TrackFollowedObject(GameObject obj)
    {
        if (obj != null && toFollowSet.Add(obj))
        {
            toFollow.Add(obj);
        }
    }

    private void UntrackFollowedObject(GameObject obj)
    {
        if (obj != null && toFollowSet.Remove(obj))
        {
            toFollow.Remove(obj);
        }
    }

    private void HandleSelectInteractionInternal(SelectEnterEventArgs ev)
    {
        SelectInteraction(ev);
        OnAgentSelected?.Invoke(ev);
    }

    private void HandleHoverEnterInteractionInternal(HoverEnterEventArgs ev)
    {
        HoverEnterInteraction(ev);
        OnAgentHoverEntered?.Invoke(ev);
    }

    private void HandleHoverExitInteractionInternal(HoverExitEventArgs ev)
    {
        HoverExitInteraction(ev);
        OnAgentHoverExited?.Invoke(ev);
    }

    private void instantiateGO(GameObject obj, String name, PropertiesGAMA prop)
    {
        obj.name = name;
        if (prop.toFollow)
        {
            TrackFollowedObject(obj);
        }
        if (!string.IsNullOrEmpty(prop.tag))
            obj.tag = prop.tag;

        if (prop.isInteractable)
        {
            if (interactionManager == null)
                interactionManager = GameObject.FindFirstObjectByType<XRInteractionManager>();

            UnityEngine.XR.Interaction.Toolkit.Interactables.XRBaseInteractable interaction;
            if (prop.isGrabable)
            {
                interaction = obj.AddComponent<UnityEngine.XR.Interaction.Toolkit.Interactables.XRGrabInteractable>();
                Rigidbody rb = obj.GetComponent<Rigidbody>();
                if (rb != null && prop.constraints != null && prop.constraints.Count == 6)
                {
                    if (prop.constraints[0]) rb.constraints |= RigidbodyConstraints.FreezePositionX;
                    if (prop.constraints[1]) rb.constraints |= RigidbodyConstraints.FreezePositionY;
                    if (prop.constraints[2]) rb.constraints |= RigidbodyConstraints.FreezePositionZ;
                    if (prop.constraints[3]) rb.constraints |= RigidbodyConstraints.FreezeRotationX;
                    if (prop.constraints[4]) rb.constraints |= RigidbodyConstraints.FreezeRotationY;
                    if (prop.constraints[5]) rb.constraints |= RigidbodyConstraints.FreezeRotationZ;
                }
            }
            else
            {
                interaction = obj.AddComponent<UnityEngine.XR.Interaction.Toolkit.Interactables.XRSimpleInteractable>();
            }

            if (interaction.colliders.Count == 0)
            {
                scratchColliders.Clear();
                obj.GetComponentsInChildren(true, scratchColliders);
                for (int i = 0; i < scratchColliders.Count; i++)
                {
                    interaction.colliders.Add(scratchColliders[i]);
                }
            }

            interaction.interactionManager = interactionManager;
            interaction.ProcessInteractable(XRInteractionUpdateOrder.UpdatePhase.Dynamic);
            interaction.selectEntered.AddListener(HandleSelectInteractionInternal);
            interaction.firstHoverEntered.AddListener(HandleHoverEnterInteractionInternal);
            interaction.hoverExited.AddListener(HandleHoverExitInteractionInternal);
        }

        OnAgentSpawned?.Invoke(obj, prop);
    }

    private GameObject TryPopFromPool(PropertiesGAMA prop)
    {
        if (!enableAgentPooling || prop == null || string.IsNullOrEmpty(prop.id))
            return null;

        if (prefabPools.TryGetValue(prop.id, out Queue<GameObject> pool))
        {
            while (pool.Count > 0)
            {
                GameObject pooled = pool.Dequeue();
                if (pooled != null)
                    return pooled;
            }
        }
        return null;
    }

    private void ReleaseOrDestroyAgent(GameObject obj, PropertiesGAMA prop)
    {
        if (obj == null) return;

        OnAgentDespawned?.Invoke(obj);
        UntrackFollowedObject(obj);
        animatorCache.Remove(obj);

        if (enableAgentPooling && prop != null && prop.hasPrefab && !string.IsNullOrEmpty(prop.id))
        {
            if (poolRoot == null)
            {
                GameObject rootObj = new GameObject("GAMA_AgentPool");
                rootObj.SetActive(false);
                poolRoot = rootObj.transform;
            }

            // Reset any runtime MaterialPropertyBlock overrides (e.g., hover/selection tint) before pooling
            ScratchRenderers.Clear();
            obj.GetComponentsInChildren(true, ScratchRenderers);
            for (int i = 0; i < ScratchRenderers.Count; i++)
            {
                if (ScratchRenderers[i] != null)
                    ScratchRenderers[i].SetPropertyBlock(null);
            }

            obj.SetActive(false);
            obj.transform.SetParent(poolRoot, false);

            if (!prefabPools.TryGetValue(prop.id, out Queue<GameObject> pool))
            {
                pool = new Queue<GameObject>();
                prefabPools[prop.id] = pool;
            }
            pool.Enqueue(obj);
            return;
        }

        obj.transform.position = new Vector3(0, -100, 0);
        GameObject.Destroy(obj);
    }

    private GameObject instantiatePrefab(String name, PropertiesGAMA prop, bool initGame)
    {
        if (prop.prefabObj == null)
        {
            prop.loadPrefab(parameters.precision);
        }
        if (prop.prefabObj == null)
        {
            Debug.LogWarning("SimulationManager: Could not load prefab '" + prop.prefab + "' for agent '" + name + "'");
            return null;
        }

        float scale = ((float)prop.size) / parameters.precision;
        GameObject obj = !initGame ? TryPopFromPool(prop) : null;
        bool reusedFromPool = obj != null;

        if (reusedFromPool)
        {
            obj.transform.SetParent(null, false);
            obj.transform.localScale = new Vector3(scale, scale, scale);
            obj.name = name;
            if (!string.IsNullOrEmpty(prop.tag))
                obj.tag = prop.tag;
            if (prop.toFollow)
                TrackFollowedObject(obj);

            if (obj.TryGetComponent<Rigidbody>(out var rb) && !rb.isKinematic)
            {
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }

            obj.SetActive(true);
            geometryMap[name] = new List<object>(2) { obj, prop };
            OnAgentSpawned?.Invoke(obj, prop);
            return obj;
        }

        obj = Instantiate(prop.prefabObj);
        obj.transform.localScale = new Vector3(scale, scale, scale);
        obj.SetActive(true);

        if (prop.hasCollider)
        {
            if (obj.TryGetComponent<LODGroup>(out var lod))
            {
                foreach (LOD l in lod.GetLODs())
                {
                    if (l.renderers == null || l.renderers.Length == 0 || l.renderers[0] == null) continue;
                    GameObject b = l.renderers[0].gameObject;
                    Collider c = b.GetComponent<Collider>();
                    if (c != null && c.bounds.extents.x == 0)
                        c = null;

                    if (c == null)
                    {
                        b.AddComponent<BoxCollider>();
                    }
                }
            }
            else
            {
                Collider c = obj.GetComponent<Collider>();
                if (c != null && c.bounds.extents.x == 0)
                    c = null;
                if (c == null)
                {
                    obj.AddComponent<BoxCollider>();
                }
            }
        }

        if (!initGame)
        {
            geometryMap[name] = new List<object>(2) { obj, prop };
        }
        instantiateGO(obj, name, prop);
        return obj;
    }

    private void UpdateAgentsList()
    {
        ManageOtherInformation();
        toRemove.Clear();
        toRemove.UnionWith(geometryMap.Keys);

        GenerateGeometries(false, toRemove);

        foreach (string id in toRemove)
        {
            List<object> o = geometryMap[id];
            GameObject obj = (GameObject)o[0];
            PropertiesGAMA p = o.Count > 1 ? (PropertiesGAMA)o[1] : null;
            geometryMap.Remove(id);
            ReleaseOrDestroyAgent(obj, p);
        }
    }

    protected virtual void ManageAttributes(List<Attributes> attributes)
    {

    }

    protected virtual void ManageOtherInformation()
    {

    }

    // ############################################# HANDLERS ########################################
    private void HandleConnectionStateChanged(ConnectionState state)
    {
        Debug.Log("HandleConnectionStateChanged: " + state);
        // player has been added to the simulation by the middleware
        if (state == ConnectionState.AUTHENTICATED)
        {
            Debug.Log("SimulationManager: Player added to simulation, waiting for initial parameters");
            UpdateGameState(GameState.LOADING_DATA);
        }
    }


    protected virtual void OtherUpdate()
    {

    }

    protected virtual void TriggerMainButton()
    {

    }

    protected virtual void HoverEnterInteraction(HoverEnterEventArgs ev)
    {
    }

    protected virtual void HoverExitInteraction(HoverExitEventArgs ev)
    {

    }

    protected virtual void SelectInteraction(SelectEnterEventArgs ev)
    {

    }


    static public void ChangeColor(GameObject obj, Color color)
    {
        if (obj == null) return;

        if (sharedColorBlock == null)
            sharedColorBlock = new MaterialPropertyBlock();

        ScratchRenderers.Clear();
        obj.GetComponentsInChildren(true, ScratchRenderers);

        for (int i = 0; i < ScratchRenderers.Count; i++)
        {
            Renderer r = ScratchRenderers[i];
            if (r == null) continue;

            Material sharedMat = r.sharedMaterial;
            if (sharedMat == null) continue;

            r.GetPropertyBlock(sharedColorBlock);
            for (int j = 0; j < ColorPropertyIds.Length; j++)
            {
                if (sharedMat.HasProperty(ColorPropertyIds[j]))
                {
                    sharedColorBlock.SetColor(ColorPropertyIds[j], color);
                    break;
                }
            }
            r.SetPropertyBlock(sharedColorBlock);
        }
    }

    private void DispatchCustomMessage(string content)
    {
        ManageOtherMessages(content);
        OnCustomMessageReceived?.Invoke(content);
    }
    protected virtual void AdditionalInitAfterGeomLoading()
    {
         
    }
    protected virtual void ManageOtherMessages(string content)
    {

    }

    private void HandleServerMessageReceived(String firstKey, String content)
    {

        if (content == null || content.Equals("{}")) return;
        if (firstKey == null)
        {
            if (content.Contains("pong"))
            {
                currentTimePing = 0;
                return;
            }
            else if (content.Contains("pointsLoc"))
                firstKey = "pointsLoc";
            else if (content.Contains("precision"))
                firstKey = "precision";
            else if (content.Contains("properties"))
                firstKey = "properties";
            else if (content.Contains("endOfGame"))
                firstKey = "endOfGame";
            else if (content.Contains("rows"))
                firstKey = "rows";
            else if (content.Contains("wallId"))
                firstKey = "wallId";
            else if (content.Contains("teleportId"))
                firstKey = "teleportId";
            else if (content.Contains("indexX"))
                firstKey = "indexX";
            else if (content.Contains("enableMove"))
                firstKey = "enableMove";
            else if (content.Contains("triggers"))
                firstKey = "triggers";

            else
            {
                DispatchCustomMessage(content);
                return;
            }

        }


        switch (firstKey)
        {
            // handle general informations about the simulation
            case "precision":
                parameters = ConnectionParameter.CreateFromJSON(content);
                converter = new CoordinateConverter(parameters.precision, GamaCRSCoefX, GamaCRSCoefY, GamaCRSCoefZ, GamaCRSOffsetX, GamaCRSOffsetY, GamaCRSOffsetZ);
                TimeSendPosition = (0.0f + parameters.minPlayerUpdateDuration) / (parameters.precision + 0.0f);
                GameObject loc = (locomotion != null && locomotion.Count > 0) ? locomotion[0] : null;
                if (loc != null)
                {
                    MoveHorizontal h = loc.GetComponent<MoveHorizontal>();
                    MoveVertical v = loc.GetComponent<MoveVertical>();
                   
                    if (h != null)
                    {
                   
                        if (parameters.speedx != -1) h.speed = Convert.ToSingle(parameters.speedx);
                        if (parameters.speedrotation != -1) h.speedRotation = Convert.ToSingle(parameters.speedrotation);
                        h.Strafe = parameters.strafe;
                    }
                    if (v != null)
                    {
                        if ( parameters.miny != -1) v.minY = Convert.ToSingle(parameters.miny);
                        if ( parameters.maxy != -1) v.maxY = Convert.ToSingle(parameters.maxy);
                        if (parameters.speedy != -1) v.Speed = Convert.ToSingle(parameters.speedy);

                    } 
                }

                GameObject moveObj = GameObject.FindGameObjectWithTag("move");
                if (moveObj != null)
                {
                    UnityEngine.XR.Interaction.Toolkit.Samples.StarterAssets.DynamicMoveProvider p = moveObj.GetComponent<UnityEngine.XR.Interaction.Toolkit.Samples.StarterAssets.DynamicMoveProvider>();
                    if (parameters.speedx != -1) p.moveSpeed = Convert.ToSingle(parameters.speedx);
                    p.enableStrafe = parameters.strafe;


                }
                handleGroundParametersRequested = true;
                handleGeometriesRequested = true;

                if (gamaPlayerController != null)
                {
                    gamaPlayerController.ApplyGamaParameters(parameters);
                }

                if (cachedMainCamera == null)
                    cachedMainCamera = Camera.main;
                if (cachedMainCamera != null)
                {
                    if (parameters.cameraclippingfar != -1) cachedMainCamera.farClipPlane = Convert.ToSingle(parameters.cameraclippingfar);
                    if (parameters.cameraclippingnear != -1) cachedMainCamera.nearClipPlane = Convert.ToSingle(parameters.cameraclippingnear);
                }

                OnParametersReceived?.Invoke(parameters);
                break;

            case "properties":
                propertiesGAMA = AllProperties.CreateFromJSON(content);
                propertyMap = new Dictionary<string, PropertiesGAMA>();
                if (propertiesGAMA != null && propertiesGAMA.properties != null)
                {
                    foreach (PropertiesGAMA p in propertiesGAMA.properties)
                    {
                        propertyMap[p.id] = p;
                    }
                }
                break;

            // handle agents while simulation is running
            case "pointsLoc":
                if (infoWorld == null)
                {
                    infoWorld = WorldJSONInfo.CreateFromJSON(content);
                }
                break;
            case "endOfGame":
                EndOfGameInfo infoEoG = EndOfGameInfo.CreateFromJSON(content);
                StaticInformation.endOfGame = infoEoG.endOfGame;
                SceneManager.LoadScene("End of Game Menu");
                break;
            case "rows":
                pendingDemUpdates.Enqueue(DEMData.CreateFromJSON(content));
                break;
            case "wallId":
                pendingWallUpdates.Enqueue(WallInfo.CreateFromJSON(content));
                break;
            case "teleportId":
                pendingTeleportUpdates.Enqueue(TeleoportAreaInfo.CreateFromJSON(content));
                break;
            case "indexX":
                pendingDemLocUpdates.Enqueue(DEMDataLoc.CreateFromJSON(content));
                break;
            case "enableMove":
                pendingEnableMoveUpdates.Enqueue(EnableMoveInfo.CreateFromJSON(content));
                break;
            case "triggers":
                pendingAnimationUpdates.Enqueue(AnimationInfo.CreateFromJSON(content));
                break;
            default:
                DispatchCustomMessage(content);
                break;
        }

    }

    private void HandleConnectionAttempted(bool success)
    {
        Debug.Log("SimulationManager: Connection attempt " + (success ? "successful" : "failed"));
        if (success)
        {
            if (IsGameState(GameState.MENU))
            {
                Debug.Log("SimulationManager: Successfully connected to middleware");
                UpdateGameState(GameState.WAITING);
            }
        }
        else
        {
            // stay in MENU state
            Debug.Log("Unable to connect to middleware");
        }
    }

    private void TryReconnect()
    {
        ConnectionManager.Instance.SendExecutableAsk("ping_GAMA", connectionID);

        currentTimePing = maxTimePing;
        Debug.Log("Sent Ping test");

    }

    // ############################################# UTILITY FUNCTIONS ########################################


    public void RestartGame()
    {
        OnGameRestarted?.Invoke();
        SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
    }

    public bool IsGameState(GameState state)
    {
        return currentState == state;
    }


    public GameState GetCurrentState()
    {
        return currentState;
    }

    public bool TryGetAgent(string agentName, out GameObject agentObj)
    {
        if (geometryMap != null && !string.IsNullOrEmpty(agentName) && geometryMap.TryGetValue(agentName, out List<object> entry) && entry != null && entry.Count > 0)
        {
            agentObj = entry[0] as GameObject;
            return agentObj != null;
        }
        agentObj = null;
        return false;
    }

    public void SendActionToGama(string actionName, Dictionary<string, string> arguments = null)
    {
        if (ConnectionManager.Instance == null || string.IsNullOrEmpty(actionName)) return;
        ConnectionManager.Instance.SendExecutableAsk(actionName, arguments ?? connectionID);
    }


}


// ############################################################
public enum GameState
{
    // not connected to middleware
    MENU,
    // connected to middleware, waiting for authentication
    WAITING,
    // connected to middleware, authenticated, waiting for initial data from middleware
    LOADING_DATA,
    // connected to middleware, authenticated, initial data received, simulation running
    GAME,
    END,
    CRASH
}