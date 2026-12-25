using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using NSFGrant.Content;
using NSFGrant.Core;
using NSFGrant.Docent;
using NSFGrant.Gaze;
using NSFGrant.Interaction;
using NSFGrant.Logging;
using NSFGrant.Session;
using NSFGrant.Stations;
using NSFGrant.Survey;
using NSFGrant.Vera;

namespace NSFGrant.EditorTools
{
    /// <summary>
    /// Builds the UN SDG Discovery Hall study scene from the menu:
    /// NSF Grant &gt; Build Discovery Hall Scene.
    ///
    /// Station content comes from <see cref="SdgContentLibrary"/> — the
    /// curated copy, case studies, docent personas (MINERVA / HINA / BHUMI)
    /// and resource links produced by the SJSU LTI Lab UN SDG student team.
    /// Run NSF Grant &gt; Download SDG Media Assets first to pull the official
    /// goal icons and SDG 13 photos; the builder applies them when present.
    ///
    /// The scene carries both a VR rig (Quest) and a desktop rig (laptop /
    /// WebGL); the PlatformRigSwitcher picks one at runtime so the same
    /// build serves both participant groups.
    /// </summary>
    public static class DiscoveryHallBuilder
    {
        private const string TexturesDir = "Assets/StudyContent/Textures";

        [MenuItem("NSF Grant/Build Discovery Hall Scene")]
        public static void BuildDiscoveryHall()
        {
            // The baked detail textures are deleted and recreated as assets
            // each build; drop stale references so a rebuild in the same
            // editor session re-bakes instead of pointing at dead assets.
            _plasterTexture = null;
            _terrazzoTexture = null;
            WaterFlowBaker.Reset();
            ProceduralPlanter.Reset();
            ProceduralDocent.Reset();
            SurfaceWear.Reset();
            _contactShadows.Clear();
            _contactShadowMaterials.Clear();
            System.Array.Clear(_hubPlaques, 0, _hubPlaques.Length);
            CornerOcclusion.Reset();

            Scene scene = EditorSceneManager.NewScene(
                NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            var defaultCamera = GameObject.Find("Main Camera");
            if (defaultCamera != null)
            {
                Object.DestroyImmediate(defaultCamera);
            }

            // --- Rigs (one active at runtime, chosen by PlatformRigSwitcher).
            GameObject vrRig = SampleSceneBuilder.CreateCameraRig(
                out Transform centerEye, out OVREyeGaze leftEye, out OVREyeGaze rightEye);
            vrRig.AddComponent<VRInteractor>();

            // Teleport + snap-turn locomotion - the hall's ~32 m hub-to-room
            // arc is far past any realistic Guardian space, so this is
            // required to reach the rooms at all in VR, not just polish.
            var ovrRigComponent = vrRig.GetComponent<OVRCameraRig>();
            Transform controllerAnchor = ovrRigComponent.rightControllerAnchor != null
                ? ovrRigComponent.rightControllerAnchor
                : centerEye;
            var locomotion = vrRig.AddComponent<VRLocomotion>();
            var locomotionSo = new SerializedObject(locomotion);
            locomotionSo.FindProperty("rigRoot").objectReferenceValue = vrRig.transform;
            locomotionSo.FindProperty("controllerAnchor").objectReferenceValue = controllerAnchor;
            locomotionSo.FindProperty("centerEye").objectReferenceValue = centerEye;
            locomotionSo.ApplyModifiedPropertiesWithoutUndo();

            // Controller-tracked hand visuals - without a body
            // representation, selection and the teleport arc fire from
            // thin air, which reads as broken in the headset.
            CreateHandVisual(ovrRigComponent.leftControllerAnchor,
                XRInputBridge.Hand.Left, "LeftHand");
            CreateHandVisual(ovrRigComponent.rightControllerAnchor,
                XRInputBridge.Hand.Right, "RightHand");

            // Pose drivers on the rig anchors. Inert on the native Quest
            // build (OVRCameraRig drives its own anchors, so they disable
            // themselves), but in a WebXR build Meta's SDK is absent and
            // these are what make the head and hands track at all - see
            // XRPoseDriver. Added here so ONE generated scene serves both
            // build targets.
            AddPoseDriver(centerEye, XRPoseDriver.TrackedNode.Head);
            AddPoseDriver(ovrRigComponent.leftControllerAnchor,
                XRPoseDriver.TrackedNode.LeftHand);
            AddPoseDriver(ovrRigComponent.rightControllerAnchor,
                XRPoseDriver.TrackedNode.RightHand);
            // WebXR Export poses + reads the controllers only through its
            // WebXRController component (it doesn't publish them as Unity XR
            // devices). Added disabled; WebXRControllerGate enables it only
            // in a WebGL player, so the Quest APK is unaffected.
            if (ovrRigComponent.leftControllerAnchor != null)
            {
                NSFGrant.WebXRAdapter.WebXRInput.AddControllerTo(
                    ovrRigComponent.leftControllerAnchor.gameObject, left: true);
            }
            if (ovrRigComponent.rightControllerAnchor != null)
            {
                NSFGrant.WebXRAdapter.WebXRInput.AddControllerTo(
                    ovrRigComponent.rightControllerAnchor.gameObject, left: false);
            }

            GameObject desktopRig = CreateDesktopRig();

            var rigs = new GameObject("Rigs");
            vrRig.transform.SetParent(rigs.transform);
            desktopRig.transform.SetParent(rigs.transform);
            var switcher = rigs.AddComponent<PlatformRigSwitcher>();
            var switcherSo = new SerializedObject(switcher);
            switcherSo.FindProperty("vrRig").objectReferenceValue = vrRig;
            switcherSo.FindProperty("desktopRig").objectReferenceValue = desktopRig;
            switcherSo.ApplyModifiedPropertiesWithoutUndo();
            // Opt-in (?debug=1) XR telemetry for build testing; inert otherwise.
            rigs.AddComponent<XRDiagnostics>().Configure(vrRig.transform);

            // --- Study stack.
            var study = new GameObject("AttentionStudy");
            var gazeProvider = study.AddComponent<GazeProvider>();
            study.AddComponent<FixationDetector>();
            study.AddComponent<GazeRaycaster>();
            study.AddComponent<AttentionDataLogger>();
            study.AddComponent<StudyEventLogger>();
            // Low-rate screenshot capture enabled per the team's request;
            // RemoteDataUploader ships these PNGs alongside the CSVs.
            var screenshots = study.AddComponent<ScreenshotCapture>();
            var shotSo = new SerializedObject(screenshots);
            shotSo.FindProperty("captureEnabled").boolValue = true;
            shotSo.ApplyModifiedPropertiesWithoutUndo();
            // Endpoint comes from upload.config.json (gitignored) because
            // this scene is regenerated for every build.
            UploadConfig.ApplyTo(study.AddComponent<RemoteDataUploader>());
            study.AddComponent<StudyConditionManager>();
            study.AddComponent<VeraBridge>();
            study.AddComponent<VeraConfig>();
            study.AddComponent<VeraPluginAdapter>();
            var counterbalance = study.AddComponent<CounterbalanceManager>();
            var cbSo = new SerializedObject(counterbalance);
            cbSo.FindProperty("rigRoot").objectReferenceValue = rigs.transform;
            cbSo.ApplyModifiedPropertiesWithoutUndo();
            var sessionController = study.AddComponent<SessionController>();
            // StudyIntake owns the session lifecycle (URL params / intake
            // panel / VR auto-start), so the controller must not auto-start.
            var sessionSo = new SerializedObject(sessionController);
            sessionSo.FindProperty("autoStart").boolValue = false;
            sessionSo.ApplyModifiedPropertiesWithoutUndo();
            var studyIntake = study.AddComponent<StudyIntake>();

            // Light gamification: rooms-explored progress + completion badge.
            var progress = study.AddComponent<ProgressTracker>();
            var progressSo = new SerializedObject(progress);
            progressSo.FindProperty("session").objectReferenceValue = sessionController;
            progressSo.ApplyModifiedPropertiesWithoutUndo();

            var gazeSo = new SerializedObject(gazeProvider);
            gazeSo.FindProperty("centerEyeAnchor").objectReferenceValue = centerEye;
            gazeSo.FindProperty("leftEyeGaze").objectReferenceValue = leftEye;
            gazeSo.FindProperty("rightEyeGaze").objectReferenceValue = rightEye;
            gazeSo.ApplyModifiedPropertiesWithoutUndo();

            // --- Pre/post knowledge quiz.
            var quizRunner = study.AddComponent<QuizRunner>();
            var quizAsset = CreateQuizAsset();
            var quizSo = new SerializedObject(quizRunner);
            quizSo.FindProperty("quiz").objectReferenceValue = quizAsset;
            quizSo.ApplyModifiedPropertiesWithoutUndo();

            // --- Post-exploration value-ranking task.
            var rankingRunner = study.AddComponent<ValueRankingRunner>();
            // In-headset front end for the same surveys (IMGUI never
            // renders into the XR eye buffers). Self-wires to the runners
            // on this object.
            study.AddComponent<VRSurveyPanel>();
            var rankingAsset = CreateValueRankingAsset();
            var rankingSo = new SerializedObject(rankingRunner);
            rankingSo.FindProperty("definition").objectReferenceValue = rankingAsset;
            rankingSo.ApplyModifiedPropertiesWithoutUndo();

            // Wire the survey runners StudyIntake drives through the flow.
            var intakeSo = new SerializedObject(studyIntake);
            intakeSo.FindProperty("session").objectReferenceValue = sessionController;
            intakeSo.FindProperty("quiz").objectReferenceValue = quizRunner;
            intakeSo.FindProperty("ranking").objectReferenceValue = rankingRunner;
            intakeSo.ApplyModifiedPropertiesWithoutUndo();

            // --- Hall geometry, lighting and ambience.
            CreateHallEnvironment();

            // --- Three exhibit rooms radiate from the central hub (the
            // ReadingNation Waterfall FrameVR layout): corridors at 120
            // degrees, room front walls 10 m out, hub walls at 6 m.
            var stationComponents = new List<SdgStation>();
            float[] angles = { -120f, 0f, 120f };
            const float radius = 16f;

            for (int i = 0; i < SdgContentLibrary.Stations.Length && i < angles.Length; i++)
            {
                Vector3 center = Quaternion.Euler(0f, angles[i], 0f) * (Vector3.forward * radius);
                stationComponents.Add(BuildStation(SdgContentLibrary.Stations[i], center));
            }

            // Each hub doorway's plaque names the room behind it, so it must
            // move with that room: CounterbalanceManager permutes the station
            // roots between the arc slots at session start, and a plaque left
            // on the (static) hub wall then named the wrong room for most
            // assignments. Station poses are rotations of one another about
            // the hub center, so a plaque parented to its station lands on
            // the matching doorway whichever slot the station is given.
            for (int i = 0; i < stationComponents.Count && i < _hubPlaques.Length; i++)
            {
                if (_hubPlaques[i] != null)
                {
                    _hubPlaques[i].SetParent(stationComponents[i].transform, true);
                }
            }

            // --- Docent route (active only in Condition C).
            var docentRoot = new GameObject("DocentGuide");
            var beacon = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            beacon.name = "DocentBeacon";
            beacon.transform.SetParent(docentRoot.transform);
            beacon.transform.localScale = Vector3.one * 0.6f;
            Object.DestroyImmediate(beacon.GetComponent<Collider>());
            // Pulsing glow (Condition C navigation aid) on the GPU; falls
            // back to a static emissive material if the shader is missing.
            var pulseShader = Shader.Find("NSFGrant/EmissivePulse");
            Material beaconMat;
            if (pulseShader != null)
            {
                beaconMat = new Material(pulseShader);
                beaconMat.SetColor("_Color", Color.cyan);
            }
            else
            {
                beaconMat = new Material(beacon.GetComponent<Renderer>().sharedMaterial)
                {
                    color = Color.cyan
                };
                beaconMat.EnableKeyword("_EMISSION");
                beaconMat.SetColor("_EmissionColor", Color.cyan);
            }
            beacon.GetComponent<Renderer>().sharedMaterial = beaconMat;

            var docent = docentRoot.AddComponent<DocentGuide>();
            var docentSo = new SerializedObject(docent);
            docentSo.FindProperty("beacon").objectReferenceValue = beacon;
            var routeProp = docentSo.FindProperty("route");
            routeProp.arraySize = stationComponents.Count;
            for (int i = 0; i < stationComponents.Count; i++)
            {
                routeProp.GetArrayElementAtIndex(i).objectReferenceValue = stationComponents[i];
            }
            docentSo.ApplyModifiedPropertiesWithoutUndo();

            // Contact shadows last: they sit on whatever floor is under their
            // objects, so every floor must exist first.
            CreateContactShadows();

            // --- Save.
            const string path = "Assets/Scenes/DiscoveryHall.unity";
            System.IO.Directory.CreateDirectory("Assets/Scenes");
            EditorSceneManager.SaveScene(scene, path);
            Debug.Log($"[DiscoveryHallBuilder] Discovery Hall saved to {path}");
        }

        /// <summary>
        /// Adds a VRHandVisual host under a controller anchor. No-op if the
        /// SDK didn't produce that anchor (the component's Awake builds the
        /// actual hand geometry at runtime).
        /// </summary>
        private static void CreateHandVisual(Transform anchor,
            XRInputBridge.Hand hand, string name)
        {
            if (anchor == null)
            {
                Debug.LogWarning($"[DiscoveryHallBuilder] No controller anchor for {name}; " +
                                  "hand visual skipped.");
                return;
            }
            var go = new GameObject(name);
            go.transform.SetParent(anchor, false);
            var handVisual = go.AddComponent<VRHandVisual>();
            var so = new SerializedObject(handVisual);
            so.FindProperty("hand").intValue = (int)hand;
            so.ApplyModifiedPropertiesWithoutUndo();

            // Laser pointer from the same controller: aim aid and the
            // trigger's selection pointer (see VRLaserPointer/VRInteractor).
            var laser = go.AddComponent<VRLaserPointer>();
            var laserSo = new SerializedObject(laser);
            laserSo.FindProperty("hand").intValue = (int)hand;
            laserSo.ApplyModifiedPropertiesWithoutUndo();
        }

        /// <summary>
        /// Attaches an <see cref="XRPoseDriver"/> to a rig anchor. Harmless on
        /// the Meta path (the component disables itself when OVRCameraRig is
        /// driving); essential on WebXR, where nothing else moves the anchors.
        /// </summary>
        private static void AddPoseDriver(Transform anchor, XRPoseDriver.TrackedNode node)
        {
            if (anchor == null)
            {
                return;
            }
            var driver = anchor.gameObject.AddComponent<XRPoseDriver>();
            var so = new SerializedObject(driver);
            so.FindProperty("node").intValue = (int)node;
            // Hands should vanish with their controller; the head must not.
            so.FindProperty("hideWhenUntracked").boolValue =
                node != XRPoseDriver.TrackedNode.Head;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static GameObject CreateDesktopRig()
        {
            var player = new GameObject("DesktopPlayer");
            player.transform.position = new Vector3(0f, 0f, -2f);

            var controller = player.AddComponent<CharacterController>();
            controller.height = 1.8f;
            controller.center = new Vector3(0f, 0.9f, 0f);

            var camGo = new GameObject("DesktopCamera");
            camGo.transform.SetParent(player.transform, false);
            camGo.transform.localPosition = new Vector3(0f, 1.6f, 0f);
            camGo.tag = "MainCamera";
            camGo.AddComponent<Camera>();
            camGo.AddComponent<AudioListener>();
            // Post-processing (tonemapping/grade) on the desktop/WebGL camera
            // only; the Quest rig stays without it to protect the 72 Hz budget.
            var camData = camGo.GetComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>()
                          ?? camGo.AddComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>();
            camData.renderPostProcessing = true;
            // The desktop keeps real-time shadows, so it skips the contact
            // shadows that stand in for them in the headset.
            camGo.GetComponent<Camera>().cullingMask &= ~(1 << XROnlyVisualLayer);

            player.AddComponent<DesktopPlayerController>();
            player.AddComponent<DesktopInteractor>();
            return player;
        }

        private static SdgStation BuildStation(SdgStationContent content, Vector3 center)
        {
            Color themeColor = ThemeColor(content);

            var root = new GameObject(content.StationId);
            root.transform.position = center;
            // Stations face the spawn point at the hall center.
            root.transform.rotation = Quaternion.LookRotation(-center.normalized, Vector3.up);

            // Trigger volume covering the room and its corridor mouth.
            var trigger = root.AddComponent<BoxCollider>();
            trigger.isTrigger = true;
            trigger.center = new Vector3(0f, 2.5f, 2.5f);
            trigger.size = new Vector3(13f, 5f, 12f);

            var station = root.AddComponent<SdgStation>();
            var stationSo = new SerializedObject(station);
            stationSo.FindProperty("stationId").stringValue = content.StationId;
            stationSo.ApplyModifiedPropertiesWithoutUndo();

            // Room floor tint: thin and colliderless so it neither trips the
            // character controller nor catches gaze rays.
            var platform = CreateVisualPrimitive(root.transform, PrimitiveType.Cylinder,
                $"{content.StationId}_Platform",
                new Vector3(0f, 0.02f, 2.4f), new Vector3(12.8f, 0.015f, 7.6f),
                Color.Lerp(themeColor, FloorColor, 0.78f));
            ApplySurfaceTexture(platform, TerrazzoTexture(), new Vector2(6f, 6f));

            // Room shell. The back wall carries the theme; sides and front
            // stay neutral so the color identifies the room without
            // overwhelming it. Front wall has a 3 m doorway to the corridor.
            var neutralWall = new Color(0.30f, 0.30f, 0.33f);
            CreateWall(root.transform, $"{content.StationId}_BackWall",
                new Vector3(0f, 2.5f, -1.2f), new Vector3(12.6f, 5f, 0.15f),
                Color.Lerp(themeColor, Color.black, 0.65f));
            CreateWall(root.transform, "SideWall_L",
                new Vector3(-6.3f, 2.5f, 2.4f), new Vector3(0.15f, 5f, 7.5f), neutralWall);
            CreateWall(root.transform, "SideWall_R",
                new Vector3(6.3f, 2.5f, 2.4f), new Vector3(0.15f, 5f, 7.5f), neutralWall);
            float segW = (12.6f - DoorWidth) / 2f;
            CreateWall(root.transform, "FrontWall_L",
                new Vector3(-(DoorWidth + segW) / 2f, 2.5f, 6f),
                new Vector3(segW, 5f, 0.15f), neutralWall);
            CreateWall(root.transform, "FrontWall_R",
                new Vector3((DoorWidth + segW) / 2f, 2.5f, 6f),
                new Vector3(segW, 5f, 0.15f), neutralWall);
            CreateWall(root.transform, "DoorLintel",
                new Vector3(0f, (DoorHeight + 5f) / 2f, 6f),
                new Vector3(DoorWidth, 5f - DoorHeight, 0.15f), neutralWall);
            // Same portal as the hub doorways, facing the corridor (room +Z;
            // the pivot's -Z is the viewer side) - but no plaque: the hub
            // doorway's plaque already names the room, and a second one
            // framed in the same view read as clutter.
            var roomDoor = new GameObject("RoomDoorPortal");
            roomDoor.transform.SetParent(root.transform, false);
            roomDoor.transform.localPosition = new Vector3(0f, 0f, 6f);
            roomDoor.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            CreateDoorPortal(roomDoor.transform, content, 0.15f, withPlaque: false);

            // Corridor to the hub (room front at 10 m from center, hub wall
            // at 6 m; the hub doorway gap lines up with these walls).
            CreateWall(root.transform, "Corridor_L",
                new Vector3(-1.575f, 2.2f, 8f), new Vector3(0.15f, 4.4f, 4.2f), neutralWall);
            CreateWall(root.transform, "Corridor_R",
                new Vector3(1.575f, 2.2f, 8f), new Vector3(0.15f, 4.4f, 4.2f), neutralWall);

            // Ceilings over the room and corridor. Visually they finish the
            // architecture (from inside a room the open sky above read as
            // unbuilt in the headset); physically their colliders seal the
            // space so the teleport arc cannot clear a wall and land the
            // participant on the void floor outside the hall. Identical in
            // every room, as is the warm ceiling light strip - symmetric,
            // so neither biases the attention measures.
            CreateWall(root.transform, "Ceiling",
                new Vector3(0f, 5.02f, 2.4f), new Vector3(12.6f, 0.12f, 7.35f),
                Color.Lerp(neutralWall, Color.black, 0.35f));
            CreateWall(root.transform, "CorridorCeiling",
                // 4.20-4.32: clears the door plaques (top 4.14) and encloses
                // the hub glass ceiling's rim (4.28-4.32, it overhangs the hub
                // walls by ~0.9 m), which a higher corridor ceiling exposed.
                new Vector3(0f, 4.26f, 8f), new Vector3(3.3f, 0.12f, 4.2f),
                Color.Lerp(neutralWall, Color.black, 0.35f));
            CreateGlowBar(root.transform, "CeilingLight",
                new Vector3(0f, 4.9f, 2.4f), new Vector3(6f, 0.06f, 0.5f),
                new Color(1f, 0.97f, 0.9f));

            // Soft, faintly theme-tinted fill light so each room reads as its
            // own space. Realtime placeholder (range stays inside the room so
            // rooms don't cross-light); bake before Quest trials - see
            // docs/AESTHETICS_PLAN.md Part D.
            CreatePointLight(root.transform, $"{content.StationId}_FillLight",
                new Vector3(0f, 4.2f, 2.4f),
                Color.Lerp(Color.white, themeColor, 0.25f), 0.9f, 12f);


            // Icon spans y 3.35-4.95; a two-line title tops out near 3.33.
            CreateLabel(root.transform, content.Title, new Vector3(0f, 2.85f, 0f), 0.05f, 26);
            CreateGoalIcon(root.transform, content, new Vector3(0f, 4.15f, 0f));
            CreatePhotoBoards(root.transform, content);
            CreateRoomInterior(root.transform, themeColor, neutralWall);

            // --- Format zones (the study's comparison conditions). Every exhibit
            // panel is the same size (StandardPanel) in every room, with
            // text fitted to fill it; what doesn't fit is behind a click (the
            // link, or the panel's detail text). Four zones on four slots; the
            // CounterbalanceManager permutes which zone occupies which slot per
            // participant at runtime.
            string overviewFirstLine = FirstLine(content.InteractiveText);
            var zoneTextPanel = CreateZone(root.transform, content.StationId, "TextPanel",
                "Overview", AttentionTarget.ContentFormat.TextPanel,
                new Vector3(ZoneSlotX[0], PanelCenterY, ZoneSlotZ[0]), themeColor,
                null, content.OverviewSummary, detailText: content.OverviewText);
            AddCounterbalanceMarker(zoneTextPanel, 0);

            var zoneDataViz = CreateZone(root.transform, content.StationId, "DataViz",
                "Progress data", AttentionTarget.ContentFormat.DataVisualization,
                new Vector3(ZoneSlotX[1], PanelCenterY, ZoneSlotZ[1]), themeColor,
                content.DataVizUrl, null,
                customBody: zone => BuildBarChart(zone.transform, content, themeColor));
            AddCounterbalanceMarker(zoneDataViz, 1);

            var zoneVideo = CreateZone(root.transform, content.StationId, "VideoKiosk",
                "Video story", AttentionTarget.ContentFormat.VideoStory,
                new Vector3(ZoneSlotX[2], PanelCenterY, ZoneSlotZ[2]), themeColor,
                content.VideoUrl, null,
                customBody: zone => BuildVideoPanel(zone.transform, content, themeColor));
            AddCounterbalanceMarker(zoneVideo, 2);

            var zoneInteractive = CreateZone(root.transform, content.StationId, "Interactive",
                "Case study", AttentionTarget.ContentFormat.InteractiveObject,
                new Vector3(ZoneSlotX[3], PanelCenterY, ZoneSlotZ[3]), themeColor,
                content.InteractiveUrl, overviewFirstLine);
            AddCounterbalanceMarker(zoneInteractive, 3);

            CreateDocent(root.transform, content, themeColor, new Vector3(5.5f, 0f, 4.9f));

            // The "What will your library do?" panel hangs on the left side
            // wall (where the references used to be), same size as every
            // other panel. Clicking it shows the room's ideas.
            string ideas = "Ideas for your library:\n\n- " + string.Join("\n- ", content.CallToActionOptions);
            var action = CreateZone(root.transform, content.StationId, "Action",
                "Your library", AttentionTarget.ContentFormat.Other,
                new Vector3(-6.1f, PanelCenterY, 2.4f), themeColor,
                null, null, detailText: ideas,
                customBody: zone => BuildActionPanel(zone.transform, themeColor));
            action.transform.localRotation = Quaternion.Euler(0f, 90f, 0f);

            // Baked corner shading, last: it is measured off the walls and
            // the exhibit slots above. One mesh shared by all three rooms.
            CornerOcclusion.AddToRoom(root.transform, content.StationId);

            return station;
        }

        // One panel size for every exhibit in every room (room parity), and
        // the four counterbalanced slots across the back of the room.
        private static readonly Vector2 StandardPanel = new Vector2(2.2f, 1.6f);
        private const float PanelCenterY = 1.5f;
        private static readonly float[] ZoneSlotX = { -3.9f, -1.3f, 1.3f, 3.9f };
        private static readonly float[] ZoneSlotZ = { 0.9f, 0.3f, 0.3f, 0.9f };

        private static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int nl = text.IndexOf('\n');
            return nl < 0 ? text : text.Substring(0, nl);
        }

        private static void AddCounterbalanceMarker(GameObject zone, int slotIndex)
        {
            var marker = zone.AddComponent<CounterbalancedZone>();
            marker.SlotIndex = slotIndex;
        }

        /// <summary>
        /// Architectural finish for an exhibit room, so the rooms stop
        /// reading as bare gray shells next to the polished hub: baseboards
        /// and crown trim on the three solid walls, theme-tinted corner
        /// pilasters with glowing capitals (echoing the hub colonnade), a
        /// theme carpet runner guiding visitors down the corridor, and a
        /// planter pair inside the door. Everything is laid out identically
        /// in every room and symmetric about the room's centerline, and the
        /// five format-zone panels are untouched - so the dressing is shared
        /// context, not a positional-salience confound (docs/
        /// AESTHETICS_PLAN.md, Part A invariants).
        /// </summary>
        private static void CreateRoomInterior(Transform root, Color themeColor, Color neutralWall)
        {
            Color trimDark = Color.Lerp(neutralWall, Color.black, 0.5f);
            var stone = new Color(0.34f, 0.35f, 0.39f);

            // Baseboards + crown trim, inset just in front of the wall faces.
            CreateWornWall(root, "Baseboard_Back",
                new Vector3(0f, 0.2f, -1.1f), new Vector3(12.6f, 0.4f, 0.1f), trimDark);
            CreateWall(root, "Crown_Back",
                new Vector3(0f, 4.78f, -1.1f), new Vector3(12.6f, 0.16f, 0.1f), trimDark);
            foreach (float x in new[] { -6.2f, 6.2f })
            {
                CreateWornWall(root, x < 0f ? "Baseboard_L" : "Baseboard_R",
                    new Vector3(x, 0.2f, 2.4f), new Vector3(0.1f, 0.4f, 7.5f), trimDark);
                CreateWall(root, x < 0f ? "Crown_L" : "Crown_R",
                    new Vector3(x, 4.78f, 2.4f), new Vector3(0.1f, 0.16f, 7.5f), trimDark);
            }

            // Corner pilasters with a theme-tinted glowing capital - the
            // room-identity accent the hub colonnade's warm ring becomes
            // inside a themed room. Four corners, symmetric.
            foreach (float x in new[] { -6.0f, 6.0f })
            {
                foreach (float z in new[] { -0.9f, 5.7f })
                {
                    var pilaster = new GameObject("Pilaster");
                    pilaster.transform.SetParent(root, false);
                    pilaster.transform.localPosition = new Vector3(x, 0f, z);
                    CreateWall(pilaster.transform, "Shaft",
                        new Vector3(0f, 2.5f, 0f), new Vector3(0.28f, 5f, 0.28f), stone);
                    CreateGlowBar(pilaster.transform, "Capital",
                        new Vector3(0f, 4.55f, 0f), new Vector3(0.34f, 0.08f, 0.34f),
                        Color.Lerp(new Color(1f, 0.93f, 0.78f), themeColor, 0.35f));
                    // Same patch at every corner of every room.
                    RequestBoxShadow(pilaster.transform, Vector3.zero,
                        new Vector2(0.28f, 0.28f), spread: 0.26f);
                }
            }

            // Theme carpet runner down the corridor (the corridor floor is
            // otherwise the bare hall terrazzo) - continues the doorway
            // sign's color cue from the hub to the room.
            // y clears the platform disc's top face (0.035) where the runner
            // crosses onto it at the door, so the two never z-fight.
            CreateVisualCube(root, "CarpetRunner",
                new Vector3(0f, 0.05f, 8f), new Vector3(2.4f, 0.012f, 4.4f),
                Color.Lerp(themeColor, FloorColor, 0.55f));

            // Greenery just inside the door, clear of the doorway and of
            // every zone panel.
            foreach (float x in new[] { -2.2f, 2.2f })
            {
                CreatePlanter(root, new Vector3(x, 0f, 5.5f), faceZ: 1f);
            }
        }

        // Front surface of a zone panel's face slab, in zone-local space.
        private const float PanelFaceZ = 0.04f;
        // Clear width of every doorway (hub exits and room doors).
        private const float DoorWidth = 3f;
        // Clear height of every doorway (hub exits and room doors).
        private const float DoorHeight = 3.1f;
        private static readonly Color PortalStone = new Color(0.44f, 0.44f, 0.47f);
        private static readonly Color PlaqueColor = new Color(0.09f, 0.10f, 0.12f);
        private static readonly Color RevealLightColor = new Color(1f, 0.93f, 0.78f);

        // Every room's theme color is rescaled to this relative luminance
        // (linear). The raw UN colors differ a lot in brightness (SDG 11
        // orange is ~3x SDG 4 red), which made one room's signage, walls and
        // floor far more salient than the others'.
        private const float ThemeLuminance = 0.16f;

        /// <summary>
        /// A room's theme color with its hue kept but its luminance equalized
        /// across rooms (see <see cref="ThemeLuminance"/>). Use this for every
        /// theme-tinted surface so no room stands out by color brightness.
        /// </summary>
        private static Color ThemeColor(SdgStationContent content)
        {
            if (!ColorUtility.TryParseHtmlString(content.ThemeColorHex, out Color raw))
            {
                return Color.gray;
            }
            Color lin = raw.linear;
            float y = 0.2126f * lin.r + 0.7152f * lin.g + 0.0722f * lin.b;
            if (y <= 1e-4f)
            {
                return raw;
            }
            float k = ThemeLuminance / y;
            var scaled = new Color(Mathf.Clamp01(lin.r * k), Mathf.Clamp01(lin.g * k),
                                   Mathf.Clamp01(lin.b * k), 1f);
            return scaled.gamma;
        }

        /// <summary>
        /// Stone doorway portal with a recessed warm reveal light, a floor
        /// threshold, and a museum plaque (SDG goal icon + number + name) on
        /// a dark panel with an equal-luminance theme accent bar. The portal
        /// is centered on <paramref name="pivot"/>'s origin with the wall in
        /// its local XY plane; the viewer is on the pivot's local -Z side.
        /// Used for all hub doorways and room doors, so every entrance is
        /// built identically - only the room's content differs. Room doors
        /// pass <paramref name="withPlaque"/> false (one label per room, at
        /// the hub). Returns the plaque, or null when none was built.
        /// </summary>
        private static Transform CreateDoorPortal(Transform pivot, SdgStationContent content,
            float wallThickness, bool withPlaque = true)
        {
            float depth = wallThickness + 0.24f;
            // Jambs stand 2 cm inside the opening so their inner faces aren't
            // coplanar with the corridor walls' (x = +/-1.5), which z-fought.
            float halfW = DoorWidth / 2f - 0.02f;
            const float jambW = 0.28f;

            // Jambs and head, deeper than the wall so the opening reads as a
            // built portal rather than a hole cut in a panel.
            foreach (float side in new[] { -1f, 1f })
            {
                CreateWornWall(pivot, "PortalJamb",
                    new Vector3(side * (halfW + jambW / 2f), DoorHeight / 2f, 0f),
                    new Vector3(jambW, DoorHeight, depth), PortalStone);
                Color plinthColor = Color.Lerp(PortalStone, Color.black, 0.35f);
                SurfaceWear.Apply(CreateVisualCube(pivot, "PortalPlinth",
                    new Vector3(side * (halfW + jambW / 2f), 0.15f, 0f),
                    new Vector3(jambW + 0.08f, 0.3f, depth + 0.06f), plinthColor), plinthColor);
                // Warm light set into the inner face of each jamb: the same
                // wayfinding cue as the old outline trim, but soft.
                CreateGlowBar(pivot, "PortalReveal",
                    new Vector3(side * (halfW - 0.012f), DoorHeight / 2f, 0f),
                    new Vector3(0.025f, DoorHeight - 0.35f, 0.08f), RevealLightColor);
            }
            CreateWall(pivot, "PortalHead",
                new Vector3(0f, DoorHeight + 0.14f, 0f),
                new Vector3(DoorWidth + jambW * 2f, 0.28f, depth), PortalStone);
            CreateVisualCube(pivot, "PortalCornice",
                new Vector3(0f, DoorHeight + 0.31f, 0f),
                new Vector3(DoorWidth + jambW * 2f + 0.2f, 0.07f, depth + 0.12f),
                Color.Lerp(PortalStone, Color.white, 0.12f));
            CreateGlowBar(pivot, "PortalRevealTop",
                new Vector3(0f, DoorHeight - 0.012f, 0f),
                new Vector3(DoorWidth - 0.05f, 0.025f, 0.08f), RevealLightColor);
            CreateVisualCube(pivot, "PortalThreshold",
                new Vector3(0f, 0.008f, 0f), new Vector3(DoorWidth, 0.016f, depth),
                Color.Lerp(PortalStone, Color.black, 0.2f));
            if (!withPlaque)
            {
                return null;
            }

            // Plaque, above the cornice on the viewer's face. The sign pivot
            // turns 180 so its +Z (the readable side of icons/text) faces
            // the viewer - which also mirrors X: the viewer's left is the
            // sign's +X, and text runs toward -X.
            const float plaqueW = 2.5f, plaqueH = 0.66f;
            float plaqueY = DoorHeight + 0.38f + plaqueH / 2f;
            var sign = new GameObject("RoomPlaque");
            sign.transform.SetParent(pivot, false);
            sign.transform.localPosition = new Vector3(0f, plaqueY, -(depth / 2f + 0.03f));
            sign.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);

            CreateVisualCube(sign.transform, "PlaquePanel", Vector3.zero,
                new Vector3(plaqueW, plaqueH, 0.04f), PlaqueColor);
            CreateVisualCube(sign.transform, "PlaqueAccent",
                new Vector3(0f, -plaqueH / 2f + 0.025f, 0.012f),
                new Vector3(plaqueW, 0.05f, 0.04f), ThemeColor(content));

            const float iconSize = 0.5f;
            CreateTexturedQuad(sign.transform, content.IconFileName, "PlaqueIcon",
                new Vector3(plaqueW / 2f - 0.1f - iconSize / 2f, 0.02f, 0.025f),
                Vector2.one * iconSize);

            // "SDG 11 - Sustainable Cities..." -> "SDG 11" / "Sustainable...".
            string title = content.Title ?? "";
            int dash = title.IndexOf(" - ", System.StringComparison.Ordinal);
            string goal = dash > 0 ? title.Substring(0, dash) : title;
            string name = dash > 0 ? title.Substring(dash + 3) : "";
            float textX = plaqueW / 2f - 0.2f - iconSize;
            CreateText(sign.transform, goal.ToUpperInvariant(),
                new Vector3(textX, 0.19f, 0.025f), 0.017f, 40, TextAnchor.MiddleLeft);
            CreateText(sign.transform, name,
                new Vector3(textX, -0.06f, 0.025f), 0.021f, 24, TextAnchor.MiddleLeft);
            return sign.transform;
        }
        private static readonly Color FrameColor = new Color(0.10f, 0.10f, 0.12f);
        private static readonly Color PanelFaceColor = new Color(0.13f, 0.14f, 0.17f);
        private static readonly Color FloorColor = new Color(0.24f, 0.24f, 0.26f);

        /// <summary>Structural wall: keeps its collider so players cannot walk through.</summary>
        private static GameObject CreateWall(Transform parent, string name,
            Vector3 localPos, Vector3 localScale, Color color)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = localScale;
            ApplyColor(go, color);
            // Every structural surface carries the baked plaster detail
            // texture - the single biggest step away from the "flat
            // primitive" look. It multiplies under the wall color, so each
            // wall keeps its authored tint.
            ApplySurfaceTexture(go, PlasterTexture(), new Vector2(3f, 1.5f));
            return go;
        }

        /// <summary>
        /// <see cref="CreateWall"/> with beveled, worn edges - for the stone
        /// people walk against and sit on (see <see cref="SurfaceWear"/>).
        /// </summary>
        private static GameObject CreateWornWall(Transform parent, string name,
            Vector3 localPos, Vector3 localScale, Color color)
        {
            var go = CreateWall(parent, name, localPos, localScale, color);
            SurfaceWear.Apply(go, color);
            return go;
        }

        /// <summary>
        /// Adds a tiling detail texture to an object's material. Only call
        /// AFTER ApplyColor (which clones the material per object) -
        /// mutating a still-shared primitive default material would texture
        /// every primitive in the scene.
        /// </summary>
        private static void ApplySurfaceTexture(GameObject go, Texture2D texture, Vector2 tiling)
        {
            if (texture == null)
            {
                return;
            }
            var material = go.GetComponent<Renderer>().sharedMaterial;
            material.mainTexture = texture;
            material.mainTextureScale = tiling;
        }

        /// <summary>Shadowless realtime point light (bake before Quest trials).</summary>
        private static void CreatePointLight(Transform parent, string name,
            Vector3 localPos, Color color, float intensity, float range)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var light = go.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = color;
            light.intensity = intensity;
            light.range = range;
            light.shadows = LightShadows.None;
        }

        /// <summary>Colliderless, steadily glowing trim bar (wayfinding accent).</summary>
        private static void CreateGlowBar(Transform parent, string name,
            Vector3 localPos, Vector3 localScale, Color color)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = localScale;
            go.GetComponent<Renderer>().sharedMaterial = SteadyGlowMaterial(color, 1.4f);
        }

        /// <summary>
        /// Constant (non-pulsing) bright emissive material, via the
        /// EmissivePulse shader with equal min/max intensity. Falls back to a
        /// plain colored material if the shader is missing.
        /// </summary>
        private static Material SteadyGlowMaterial(Color color, float intensity)
        {
            var shader = Shader.Find("NSFGrant/EmissivePulse");
            if (shader == null)
            {
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var fallback = new Material(cube.GetComponent<Renderer>().sharedMaterial)
                {
                    color = color
                };
                Object.DestroyImmediate(cube);
                return fallback;
            }
            var material = new Material(shader);
            material.SetColor("_Color", color);
            material.SetFloat("_MinIntensity", intensity);
            material.SetFloat("_MaxIntensity", intensity);
            return material;
        }

        /// <summary>
        /// A framed exhibit panel of the standard size: dark face, theme
        /// header bar and legs. The body text is fitted to fill the face as
        /// large as it can be; a link makes the panel clickable (opens the
        /// source), and so does detailText (a click swaps in the fuller text).
        /// customBody builds the face itself (the bar graph, the action panel).
        /// </summary>
        private static GameObject CreateZone(Transform parent, string stationId, string zoneName,
            string headerText, AttentionTarget.ContentFormat format,
            Vector3 localPos, Color themeColor,
            string linkUrl, string bodyText,
            string detailText = null, System.Action<GameObject> customBody = null)
        {
            Vector2 panelSize = StandardPanel;
            string id = $"{stationId}_{zoneName}";
            var go = new GameObject(id);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;

            // One collider on the zone root covers panel + header; the
            // raycasters resolve hits with GetComponentInParent, and the
            // decorative children carry no colliders of their own.
            var box = go.AddComponent<BoxCollider>();
            box.center = new Vector3(0f, 0.22f, 0f);
            box.size = new Vector3(panelSize.x + 0.16f, panelSize.y + 0.76f, 0.2f);

            AddAttentionTarget(go, id, format, stationId);

            CreateVisualCube(go.transform, "Frame",
                new Vector3(0f, 0f, -0.025f),
                new Vector3(panelSize.x + 0.14f, panelSize.y + 0.14f, 0.05f), FrameColor);
            CreateVisualCube(go.transform, "Face",
                new Vector3(0f, 0f, 0.005f),
                new Vector3(panelSize.x, panelSize.y, 0.06f), PanelFaceColor);
            float headerY = panelSize.y / 2f + 0.22f;
            CreateVisualCube(go.transform, "Header",
                new Vector3(0f, headerY, -0.01f),
                new Vector3(panelSize.x + 0.14f, 0.42f, 0.05f), themeColor);
            CreateFittedText(go.transform, headerText, new Vector3(0f, headerY, 0.02f),
                new Vector2(panelSize.x - 0.1f, 0.34f), 0.045f, 0.012f,
                TextAnchor.MiddleCenter, Color.white);

            float legHeight = localPos.y - panelSize.y / 2f;
            if (legHeight > 0.05f)
            {
                foreach (float x in new[] { -(panelSize.x / 2f - 0.12f), panelSize.x / 2f - 0.12f })
                {
                    CreateSolidCube(go.transform, "Leg",
                        new Vector3(x, -(panelSize.y / 2f + legHeight / 2f), -0.02f),
                        new Vector3(0.07f, legHeight, 0.07f), FrameColor);
                }
            }

            // Text area: the face minus a margin.
            Vector2 textBox = new Vector2(panelSize.x - 0.3f, panelSize.y - 0.3f);
            GameObject summaryText = null;
            if (customBody != null)
            {
                customBody(go);
            }
            else if (!string.IsNullOrEmpty(bodyText))
            {
                summaryText = CreateFittedText(go.transform, bodyText,
                    new Vector3(0f, 0f, PanelFaceZ + 0.005f), textBox, 0.06f, 0.012f,
                    TextAnchor.MiddleCenter, Color.white).gameObject;
            }

            GameObject detail = null;
            if (!string.IsNullOrEmpty(detailText))
            {
                detail = CreateFittedText(go.transform, detailText,
                    new Vector3(0f, 0f, PanelFaceZ + 0.005f), textBox, 0.03f, 0.008f,
                    TextAnchor.MiddleCenter, Color.white).gameObject;
                detail.name = "DetailText";
                detail.SetActive(false);
            }

            if (!string.IsNullOrEmpty(linkUrl) || detail != null)
            {
                var interactable = go.AddComponent<InteractableObject>();
                var interactableSo = new SerializedObject(interactable);
                interactableSo.FindProperty("objectId").stringValue = id;
                interactableSo.ApplyModifiedPropertiesWithoutUndo();
            }

            if (!string.IsNullOrEmpty(linkUrl))
            {
                var link = go.AddComponent<ContentLink>();
                var linkSo = new SerializedObject(link);
                linkSo.FindProperty("url").stringValue = linkUrl;
                linkSo.ApplyModifiedPropertiesWithoutUndo();
            }
            else if (detail != null)
            {
                // The summary is whatever sits on the face: the body text, or
                // the custom body's root (named "Body").
                if (summaryText == null)
                {
                    var body = go.transform.Find("Body");
                    summaryText = body != null ? body.gameObject : null;
                }
                var toggle = go.AddComponent<PanelDetailToggle>();
                var toggleSo = new SerializedObject(toggle);
                toggleSo.FindProperty("summary").objectReferenceValue = summaryText;
                toggleSo.FindProperty("detail").objectReferenceValue = detail;
                toggleSo.ApplyModifiedPropertiesWithoutUndo();
            }

            return go;
        }

        /// <summary>
        /// Text fitted to a box: wraps inside it and takes the largest size
        /// (charSize units, as CreateText) at which it still fits, within
        /// [minSize, maxSize]. TMP does the wrapping and measuring.
        /// </summary>
        private static TMPro.TextMeshPro CreateFittedText(Transform parent, string text,
            Vector3 localPos, Vector2 box, float maxSize, float minSize,
            TextAnchor anchor, Color color, bool bold = false)
        {
            var mesh = CreateTextMesh(parent, localPos, maxSize);
            SetAnchor(mesh, anchor);
            mesh.color = color;
            if (bold)
            {
                mesh.fontStyle = TMPro.FontStyles.Bold;
            }
            mesh.textWrappingMode = TMPro.TextWrappingModes.Normal;
            mesh.rectTransform.sizeDelta = box;
            mesh.text = text;
            float lo = minSize, hi = maxSize;
            for (int i = 0; i < 16; i++)
            {
                float mid = (lo + hi) / 2f;
                mesh.fontSize = 48f * mid;
                Vector2 preferred = mesh.GetPreferredValues(text, box.x, box.y);
                if (preferred.y <= box.y && preferred.x <= box.x + 0.001f)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid;
                }
            }
            mesh.fontSize = 48f * lo;
            return mesh;
        }

        /// <summary>
        /// Progress data as a horizontal bar graph: title, three labelled
        /// bars (values are percentages quoted from the UN 2025 SDG
        /// Progress Report) on a track scaled to the room's DataVizScaleMax.
        /// Laid out in the visitor's frame (u to their right); parent x is -u.
        /// </summary>
        private static void BuildBarChart(Transform zone, SdgStationContent content, Color theme)
        {
            var body = new GameObject("Body").transform;
            body.SetParent(zone, false);

            const float z = PanelFaceZ + 0.005f;
            CreateFittedText(body, content.DataVizTitle, new Vector3(0f, 0.57f, z),
                new Vector2(1.95f, 0.34f), 0.05f, 0.012f, TextAnchor.MiddleCenter, Color.white);

            int n = content.DataVizLabels.Length;
            float rowH = 0.34f, firstY = 0.2f;
            const float labelLeft = -1.0f, labelW = 0.72f, trackLeft = -0.24f, trackLen = 1.22f;
            Color barColor = Color.Lerp(theme, Color.white, 0.35f);
            Color trackColor = new Color(0.20f, 0.21f, 0.25f);
            var labelMeshes = new List<TMPro.TextMeshPro>();
            var valueMeshes = new List<TMPro.TextMeshPro>();
            for (int i = 0; i < n; i++)
            {
                float y = firstY - i * rowH;
                float frac = Mathf.Clamp01(content.DataVizValues[i] / content.DataVizScaleMax);
                float len = frac * trackLen;

                labelMeshes.Add(CreateFittedText(body, content.DataVizLabels[i], new Vector3(-labelLeft, y, z),
                    new Vector2(labelW, rowH - 0.04f), 0.04f, 0.01f, TextAnchor.MiddleLeft, Color.white));

                CreateVisualCube(body, $"Track{i}",
                    new Vector3(-(trackLeft + trackLen / 2f), y, z + 0.005f),
                    new Vector3(trackLen, rowH - 0.1f, 0.01f), trackColor);
                CreateVisualCube(body, $"Bar{i}",
                    new Vector3(-(trackLeft + len / 2f), y, z + 0.012f),
                    new Vector3(len, rowH - 0.1f, 0.012f), barColor);

                string value = content.DataVizValues[i].ToString(
                    content.DataVizValues[i] % 1f == 0f ? "0" : "0.0",
                    System.Globalization.CultureInfo.InvariantCulture) + "%";
                valueMeshes.Add(CreateFittedText(body, value, new Vector3(-(trackLeft + len - 0.04f), y, z + 0.03f),
                    new Vector2(Mathf.Min(0.5f, len - 0.06f), rowH - 0.14f), 0.04f, 0.01f,
                    TextAnchor.MiddleRight, Color.black));
            }
            // One size for every label and one for every value, so a short
            // label isn't printed bigger than its neighbours.
            UnifyFontSize(labelMeshes);
            UnifyFontSize(valueMeshes);

            CreateFittedText(body, "Source: UN SDG Report 2025", new Vector3(0f, -0.72f, z),
                new Vector2(1.95f, 0.1f), 0.02f, 0.008f, TextAnchor.MiddleCenter,
                new Color(0.75f, 0.77f, 0.82f));
        }

        /// <summary>
        /// The video's YouTube thumbnail filling the top of the panel, a play
        /// badge on it, and the video's title (the second line of VideoText)
        /// printed as large as the strip below allows. Clicking opens the video.
        /// </summary>
        private static void BuildVideoPanel(Transform zone, SdgStationContent content, Color theme)
        {
            var body = new GameObject("Body").transform;
            body.SetParent(zone, false);
            const float z = PanelFaceZ + 0.005f;

            const float thumbW = 2.0f, thumbH = thumbW * 9f / 16f, thumbY = 0.195f;
            var thumb = CreateTexturedQuad(body, content.VideoThumbFileName, "Thumbnail",
                new Vector3(0f, thumbY, z), new Vector2(thumbW, thumbH));

            // Play badge: dark disc with a white triangle, centred on the thumbnail.
            if (thumb != null)
            {
                var disc = CreateVisualPrimitive(body, PrimitiveType.Cylinder, "PlayDisc",
                    new Vector3(0f, thumbY, z + 0.01f), new Vector3(0.36f, 0.005f, 0.36f),
                    new Color(0.05f, 0.05f, 0.08f));
                disc.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                var tri = new GameObject("PlayTriangle");
                tri.transform.SetParent(body, false);
                tri.transform.localPosition = new Vector3(-0.02f, thumbY, z + 0.02f);
                var mesh = new Mesh { name = "PlayTriangle" };
                // Tip toward the visitor's right (local -x), front face toward +Z.
                mesh.vertices = new[]
                {
                    new Vector3(-0.09f, 0f, 0f), new Vector3(0.07f, -0.09f, 0f), new Vector3(0.07f, 0.09f, 0f)
                };
                mesh.triangles = new[] { 0, 1, 2 };
                mesh.RecalculateNormals();
                tri.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = tri.AddComponent<MeshRenderer>();
                var unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
                var white = new Material(unlit) { color = Color.white };
                if (white.HasProperty("_BaseColor")) white.SetColor("_BaseColor", Color.white);
                renderer.sharedMaterial = white;
            }

            string title = content.VideoText ?? "";
            int nl = title.IndexOf('\n');
            if (nl >= 0) title = title.Substring(nl + 1);
            CreateFittedText(body, title, new Vector3(0f, -0.58f, z),
                new Vector2(2.0f, 0.4f), 0.05f, 0.012f, TextAnchor.MiddleCenter, Color.white);
        }

        private static void UnifyFontSize(List<TMPro.TextMeshPro> meshes)
        {
            if (meshes.Count == 0) return;
            float min = float.MaxValue;
            foreach (var m in meshes) min = Mathf.Min(min, m.fontSize);
            foreach (var m in meshes) m.fontSize = min;
        }

        /// <summary>
        /// The "What will your library do?" panel, dressed as a poster ad: a
        /// full-bleed unlit theme-colour field, the question in a pale tint,
        /// and "TAKE ACTION!!" as a slogan, the biggest thing on the panel.
        /// Same layout in every room (only the theme colour differs).
        /// Clicking still swaps in the ideas list.
        /// </summary>
        private static void BuildActionPanel(Transform zone, Color theme)
        {
            var body = new GameObject("Body").transform;
            body.SetParent(zone, false);
            const float z = PanelFaceZ + 0.005f;
            Vector2 face = StandardPanel;

            Color field = Color.Lerp(theme, Color.black, 0.35f);
            Color tint = Color.Lerp(theme, Color.white, 0.78f);

            // Unlit so the poster stays vivid whatever the room's lighting does.
            MakeUnlit(CreateVisualCube(body, "Field", new Vector3(0f, 0f, z + 0.005f),
                new Vector3(face.x, face.y, 0.01f), field), field);

            // The question, in a pale tint of the theme colour.
            CreateFittedText(body, "WHAT WILL YOUR LIBRARY DO?",
                new Vector3(0f, 0.54f, z + 0.03f), new Vector2(1.95f, 0.46f),
                0.06f, 0.015f, TextAnchor.MiddleCenter, tint, bold: true);

            // A flat rule, then the slogan: the biggest thing on the panel.
            MakeUnlit(CreateVisualCube(body, "Rule", new Vector3(0f, 0.25f, z + 0.015f),
                new Vector3(1.7f, 0.025f, 0.012f), tint), tint);
            CreateFittedText(body, "TAKE ACTION!!",
                new Vector3(0f, -0.25f, z + 0.03f), new Vector2(1.95f, 0.92f),
                0.2f, 0.02f, TextAnchor.MiddleCenter, Color.white, bold: true);

            // Foot bar in the same tint.
            MakeUnlit(CreateVisualCube(body, "FootBar", new Vector3(0f, -face.y / 2f + 0.04f, z + 0.015f),
                new Vector3(face.x, 0.08f, 0.012f), tint), tint);
        }

        private static void MakeUnlit(GameObject go, Color color)
        {
            var unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
            var material = new Material(unlit) { color = color };
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            go.GetComponent<Renderer>().sharedMaterial = material;
        }

        private static void CreateDocent(Transform parent,
            SdgStationContent content, Color color, Vector3 localPos)
        {
            string id = $"{content.StationId}_Docent_{content.DocentName}";
            var docent = new GameObject(id);
            docent.transform.SetParent(parent, false);
            docent.transform.localPosition = localPos;
            RequestContactShadow(docent.transform, 0.8f, xrOnly: true);

            // One capsule collider over the whole figure for gaze + selection.
            var capsule = docent.AddComponent<CapsuleCollider>();
            capsule.center = new Vector3(0f, 0.95f, 0f);
            capsule.height = 1.9f;
            capsule.radius = 0.35f;

            AddAttentionTarget(docent, id,
                AttentionTarget.ContentFormat.Docent, content.StationId);

            var interactable = docent.AddComponent<InteractableObject>();
            var interactableSo = new SerializedObject(interactable);
            interactableSo.FindProperty("objectId").stringValue = id;
            interactableSo.ApplyModifiedPropertiesWithoutUndo();

            // Speech card beside the figure, on the docent's right (the
            // visitor's left), which its right arm presents - same spot
            // and size as the blockout's, so sightlines to the exhibit
            // panels are unchanged. Framed dark card with a theme header
            // carrying the docent's name (like the zone panels' headers;
            // a name floating over the figure collided with the room
            // title behind it), and a pointer toward the docent. A child
            // pivot so DocentPresence can pop it.
            var card = new GameObject("SpeechCard").transform;
            card.SetParent(docent.transform, false);
            card.localPosition = new Vector3(1.35f, 1.45f, 0f);
            CreateVisualCube(card, "CardFrame", new Vector3(0f, 0.11f, -0.012f),
                new Vector3(1.98f, 1.25f, 0.03f), FrameColor);
            CreateVisualCube(card, "CardFace", Vector3.zero,
                new Vector3(1.9f, 0.95f, 0.04f), PanelFaceColor);
            CreateVisualCube(card, "CardHeader", new Vector3(0f, 0.6f, 0.0f),
                new Vector3(1.9f, 0.22f, 0.04f), color);
            CreateFittedText(card, content.DocentName, new Vector3(0f, 0.6f, 0.03f),
                new Vector2(1.8f, 0.2f), 0.04f, 0.01f, TextAnchor.MiddleCenter, Color.white);
            var pointer = CreateVisualCube(card, "CardPointer", new Vector3(-0.99f, -0.2f, -0.012f),
                new Vector3(0.12f, 0.12f, 0.03f), FrameColor);
            pointer.transform.localRotation = Quaternion.Euler(0f, 0f, 45f);
            CreateFittedText(card, content.DocentGreeting.Replace("\n", " "),
                new Vector3(0f, -0.01f, 0.03f), new Vector2(1.8f, 0.72f), 0.04f, 0.01f,
                TextAnchor.MiddleCenter, Color.white);

            // Code-built holographic guide on a projector pedestal (see
            // ProceduralDocent), animated by DocentPresence.
            ProceduralDocent.Create(docent.transform, color, card);
            CreateDocentSparkles(docent.transform, color);

            // Stands on the visitor's left or right; the CounterbalanceManager
            // picks the side per room and participant.
            var sideSlot = docent.AddComponent<DocentSideSlot>();
            var sideSo = new SerializedObject(sideSlot);
            sideSo.FindProperty("speechCard").objectReferenceValue = card;
            sideSo.FindProperty("cardPointer").objectReferenceValue = pointer.transform;
            sideSo.ApplyModifiedPropertiesWithoutUndo();
            sideSlot.Apply(true);
        }

        /// <summary>
        /// A few theme-colored motes drifting up out of the docent's
        /// projector - the "projection" reads as live even when still.
        /// A dozen particles at most, additive.
        /// </summary>
        private static void CreateDocentSparkles(Transform parent, Color color)
        {
            var go = new GameObject("ProjectorSparkles");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(0f, 0.12f, 0f);
            go.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);

            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(2.5f, 4f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.25f, 0.45f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.018f, 0.04f);
            main.startColor = Color.Lerp(color, Color.white, 0.45f);
            main.maxParticles = 14;
            main.simulationSpace = ParticleSystemSimulationSpace.World;

            var emission = ps.emission;
            emission.rateOverTime = 3f;

            // Narrow cone pointing up (the -90 X turn), emitting from the
            // pedestal's glowing ring.
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 4f;
            shape.radius = 0.37f;
            shape.radiusThickness = 0.15f;

            var colorOverLifetime = ps.colorOverLifetime;
            colorOverLifetime.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(0.8f, 0.2f),
                    new GradientAlphaKey(0.5f, 0.7f),
                    new GradientAlphaKey(0f, 1f)
                });
            colorOverLifetime.color = grad;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.sharedMaterial = ParticleMaterial(additive: true);
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        private static void CreateGoalIcon(Transform parent,
            SdgStationContent content, Vector3 localPos)
        {
            string id = $"{content.StationId}_GoalIcon";
            var icon = CreateTexturedQuad(parent, content.IconFileName, id,
                localPos, Vector2.one * 1.6f);
            if (icon == null)
            {
                return;
            }

            // The icon is itself an AOI, so it needs its own collider; give
            // the flat quad explicit depth so gaze rays hit it reliably.
            var box = icon.AddComponent<BoxCollider>();
            box.size = new Vector3(1f, 1f, 0.05f);
            AddAttentionTarget(icon, id,
                AttentionTarget.ContentFormat.Other, content.StationId);
        }

        /// <summary>
        /// Framed UN photos (with attribution captions) hung above the side
        /// panels, flanking the goal icon.
        /// </summary>
        private static void CreatePhotoBoards(Transform parent, SdgStationContent content)
        {
            if (content.PhotoFileNames == null)
            {
                return;
            }

            for (int i = 0; i < content.PhotoFileNames.Length; i++)
            {
                float x = (i % 2 == 0 ? -1f : 1f) * (2.9f + 2.2f * (i / 2));
                string id = $"{content.StationId}_Photo{i + 1}";
                var board = new GameObject(id);
                board.transform.SetParent(parent, false);
                // High enough that the zone panels' headers (top ~2.57 m),
                // which stand in front, don't hide the photo's lower part
                // from a visitor close to the panels.
                board.transform.localPosition = new Vector3(x, 3.8f, 0.2f);

                var box = board.AddComponent<BoxCollider>();
                box.size = new Vector3(2.15f, 1.5f, 0.1f);
                AddAttentionTarget(board, id,
                    AttentionTarget.ContentFormat.Other, content.StationId);

                CreateVisualCube(board.transform, "Frame",
                    new Vector3(0f, 0f, -0.015f), new Vector3(2.12f, 1.45f, 0.04f),
                    FrameColor);
                CreateTexturedQuad(board.transform, content.PhotoFileNames[i], "Photo",
                    new Vector3(0f, 0f, 0.012f), new Vector2(2f, 1.33f));

                if (content.PhotoCaptions != null && i < content.PhotoCaptions.Length)
                {
                    CreateText(board.transform, content.PhotoCaptions[i],
                        new Vector3(0f, -0.8f, 0.012f), 0.01f, 60,
                        TextAnchor.UpperCenter);
                }
            }
        }

        /// <summary>
        /// Hall floor, lighting, fog and the welcome plinth at the spawn
        /// point. Sized for the 18 m station arc.
        /// </summary>
        private static void CreateHallEnvironment()
        {
            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.name = "Floor";
            floor.transform.localScale = new Vector3(6f, 1f, 6f); // 60 x 60 m
            ApplyColor(floor, FloorColor);
            // 26 repeats across 60 m ~= 2.3 m terrazzo tiles.
            ApplySurfaceTexture(floor, TerrazzoTexture(), new Vector2(26f, 26f));
            // The one collider spanning the whole hub+rooms+corridors
            // footprint (decorative floor tints are colliderless), so it's
            // what VRLocomotion's teleport arc validates against.
            floor.AddComponent<TeleportSurface>();

            // Museum-style light: warm key light, cool tri-light ambient, and
            // gentle fog so distant stations recede instead of popping
            // against the skyline.
            var lightGo = GameObject.Find("Directional Light");
            if (lightGo != null)
            {
                var light = lightGo.GetComponent<Light>();
                light.color = new Color(1f, 0.96f, 0.88f);
                light.intensity = 0.9f;
                light.shadows = LightShadows.Soft;
                // Straight down (skylight-style). Any oblique sun lights the
                // three doorway walls, 120 degrees apart, unequally - a
                // salience difference between rooms in an attention study.
                lightGo.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            }

            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            // Kept moderate: in Linear space with HDR off (Quest budget) the
            // old 0.62-0.78 sky ambient + key + fill lights clipped walls to
            // near-white. The desktop post stack (CreatePostProcessing) adds
            // tonemapping on top.
            RenderSettings.ambientSkyColor = new Color(0.54f, 0.58f, 0.66f);
            RenderSettings.ambientEquatorColor = new Color(0.38f, 0.39f, 0.43f);
            RenderSettings.ambientGroundColor = new Color(0.19f, 0.19f, 0.21f);
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogStartDistance = 30f;
            RenderSettings.fogEndDistance = 110f;
            RenderSettings.fogColor = new Color(0.72f, 0.79f, 0.87f);

            ApplyGradientSky();
            CreatePostProcessing();

            CreateHub();
        }

        /// <summary>
        /// Global URP Volume with a gentle grade: tonemapping to roll off the
        /// highlights that used to clip to white, slightly lower exposure,
        /// a touch more contrast/saturation, soft bloom on the emissive trim
        /// and skylight, and a light vignette. Only cameras with
        /// renderPostProcessing on use it (the desktop camera), so the Quest
        /// rig pays nothing. Environment-wide and symmetric, so it can't bias
        /// attention toward any room or condition.
        /// </summary>
        private static void CreatePostProcessing()
        {
            System.IO.Directory.CreateDirectory("Assets/StudyContent");
            const string profilePath = "Assets/StudyContent/DiscoveryHallPost.asset";
            AssetDatabase.DeleteAsset(profilePath);

            var profile = ScriptableObject.CreateInstance<UnityEngine.Rendering.VolumeProfile>();
            AssetDatabase.CreateAsset(profile, profilePath);

            var tonemap = profile.Add<UnityEngine.Rendering.Universal.Tonemapping>(true);
            tonemap.mode.Override(UnityEngine.Rendering.Universal.TonemappingMode.Neutral);

            var grade = profile.Add<UnityEngine.Rendering.Universal.ColorAdjustments>(true);
            grade.postExposure.Override(0.15f);
            grade.contrast.Override(14f);
            grade.saturation.Override(12f);

            var bloom = profile.Add<UnityEngine.Rendering.Universal.Bloom>(true);
            bloom.threshold.Override(0.9f);
            bloom.intensity.Override(0.25f);
            bloom.scatter.Override(0.6f);

            var vignette = profile.Add<UnityEngine.Rendering.Universal.Vignette>(true);
            vignette.intensity.Override(0.18f);
            vignette.smoothness.Override(0.45f);

            // Volume components are sub-assets of the profile.
            foreach (var component in profile.components)
            {
                component.hideFlags = HideFlags.HideInInspector | HideFlags.HideInHierarchy;
                AssetDatabase.AddObjectToAsset(component, profile);
            }
            AssetDatabase.SaveAssets();

            var go = new GameObject("PostProcessVolume");
            var volume = go.AddComponent<UnityEngine.Rendering.Volume>();
            volume.isGlobal = true;
            volume.sharedProfile = profile;
        }

        /// <summary>
        /// Procedural gradient skybox (NSFGrant/GradientSky), saved as a
        /// project asset so the RenderSettings.skybox reference survives scene
        /// save/reload (and stays available to tweak live in the editor's
        /// Lighting window). No-op (default sky kept) if the shader is
        /// missing. The *active* skybox is then replaced with a baked
        /// snapshot of it - see <see cref="BakeGradientSkybox"/>.
        /// </summary>
        private static void ApplyGradientSky()
        {
            var shader = Shader.Find("NSFGrant/GradientSky");
            if (shader == null)
            {
                Debug.LogWarning("[DiscoveryHallBuilder] NSFGrant/GradientSky shader " +
                                 "not found; keeping the default skybox.");
                return;
            }
            const string skyPath = "Assets/StudyContent/DiscoveryHallSky.mat";
            System.IO.Directory.CreateDirectory("Assets/StudyContent");
            AssetDatabase.DeleteAsset(skyPath);
            var skyMat = new Material(shader) { name = "DiscoveryHallSky" };
            AssetDatabase.CreateAsset(skyMat, skyPath);
            RenderSettings.skybox = skyMat;

            BakeGradientSkybox();
        }

        /// <summary>
        /// Bakes the procedural gradient into a static Cubemap + a
        /// Skybox/Cubemap material and assigns it as the active sky -
        /// sampling a baked texture costs less than a custom shader pass on
        /// Quest, and a baked Cubemap is also what the hub's reflection
        /// probe and glass-ceiling shader end up reflecting. Computed
        /// purely on the CPU (no camera render): the headless build
        /// pipeline (scripts/unity-tasks.sh) runs Unity with -nographics,
        /// where Camera.RenderToCubemap would not work. Colors/exponent are
        /// read straight off NSFGrant/GradientSky's own Properties
        /// defaults, so the bake can't drift out of sync with the shader;
        /// the shader's slow horizon drift is necessarily lost in a static
        /// snapshot. No-op if the source shader is missing.
        /// </summary>
        private static void BakeGradientSkybox()
        {
            var shader = Shader.Find("NSFGrant/GradientSky");
            if (shader == null)
            {
                return;
            }

            var source = new Material(shader);
            Color top = source.GetColor("_TopColor");
            Color horizon = source.GetColor("_HorizonColor");
            Color bottom = source.GetColor("_BottomColor");
            float exponent = source.GetFloat("_Exponent");
            Object.DestroyImmediate(source);

            // 256/face + a +/-half-LSB hash dither: a smooth gradient
            // quantized straight to 8-bit shows visible banding on a
            // headset display; the dither trades it for imperceptible noise.
            const int size = 256;
            var cubemap = new Cubemap(size, TextureFormat.RGBA32, false) { name = "DiscoveryHallSkyBaked" };
            var faces = new[]
            {
                CubemapFace.PositiveX, CubemapFace.NegativeX,
                CubemapFace.PositiveY, CubemapFace.NegativeY,
                CubemapFace.PositiveZ, CubemapFace.NegativeZ
            };
            for (int f = 0; f < faces.Length; f++)
            {
                CubemapFace face = faces[f];
                var pixels = new Color[size * size];
                for (int y = 0; y < size; y++)
                {
                    float v = (y + 0.5f) / size * 2f - 1f;
                    for (int x = 0; x < size; x++)
                    {
                        float u = (x + 0.5f) / size * 2f - 1f;
                        Vector3 dir = CubemapFaceDirection(face, u, v);
                        Color c = GradientSkyColor(dir, top, horizon, bottom, exponent);

                        // Deterministic per-pixel hash in [-0.5, 0.5] LSB.
                        uint h = (uint)(x * 374761393 + y * 668265263 + f * 2246822519);
                        h = (h ^ (h >> 13)) * 1274126177u;
                        float dither = (((h >> 8) & 0xFFFF) / 65535f - 0.5f) / 255f;
                        c.r += dither; c.g += dither; c.b += dither;

                        pixels[y * size + x] = c;
                    }
                }
                cubemap.SetPixels(pixels, face);
            }
            cubemap.Apply();

            System.IO.Directory.CreateDirectory("Assets/StudyContent");
            const string cubemapPath = "Assets/StudyContent/DiscoveryHallSkyBaked.asset";
            AssetDatabase.DeleteAsset(cubemapPath);
            AssetDatabase.CreateAsset(cubemap, cubemapPath);

            var skyboxShader = Shader.Find("Skybox/Cubemap");
            if (skyboxShader == null)
            {
                Debug.LogWarning("[DiscoveryHallBuilder] Built-in Skybox/Cubemap shader " +
                                  "not found; keeping the live procedural sky.");
                return;
            }
            var skyMat = new Material(skyboxShader) { name = "DiscoveryHallSkyBaked" };
            skyMat.SetTexture("_Tex", cubemap);

            const string matPath = "Assets/StudyContent/DiscoveryHallSkyBaked.mat";
            AssetDatabase.DeleteAsset(matPath);
            AssetDatabase.CreateAsset(skyMat, matPath);

            RenderSettings.skybox = skyMat;
        }

        // Standard OpenGL cubemap face-direction convention: (u, v) in
        // [-1, 1] map to a direction per face, with v increasing "upward" -
        // matching Unity's bottom-left-origin pixel array layout, so this
        // lines up with Cubemap.SetPixels without a vertical flip.
        private static Vector3 CubemapFaceDirection(CubemapFace face, float u, float v)
        {
            switch (face)
            {
                case CubemapFace.PositiveX: return new Vector3(1f, -v, -u).normalized;
                case CubemapFace.NegativeX: return new Vector3(-1f, -v, u).normalized;
                case CubemapFace.PositiveY: return new Vector3(u, 1f, v).normalized;
                case CubemapFace.NegativeY: return new Vector3(u, -1f, -v).normalized;
                case CubemapFace.PositiveZ: return new Vector3(u, -v, 1f).normalized;
                default: return new Vector3(-u, -v, -1f).normalized; // NegativeZ
            }
        }

        // Mirrors NSFGrant/GradientSky's frag() math exactly (minus the
        // horizon drift, which a static bake cannot represent).
        private static Color GradientSkyColor(Vector3 dir, Color top, Color horizon, Color bottom, float exponent)
        {
            float h = dir.y;
            if (h > 0f)
            {
                float t = Mathf.Pow(Mathf.Clamp01(h), exponent);
                return Color.Lerp(horizon, top, t);
            }
            float tb = Mathf.Pow(Mathf.Clamp01(-h), exponent);
            return Color.Lerp(horizon, bottom, tb);
        }

        /// <summary>
        /// Central hub the player spawns in, modeled on the team's
        /// ReadingNation Waterfall FrameVR room: a hexagonal court with a
        /// stylized waterfall feature and three doorways leading out to the
        /// exhibit rooms (at -120, 0 and +120 degrees).
        /// </summary>
        private static void CreateHub()
        {
            var hub = new GameObject("CentralHub");
            const float apothem = 6f;
            float wallWidth = 2f * apothem * Mathf.Tan(Mathf.PI / 6f) + 0.3f;
            var hubWallColor = new Color(0.30f, 0.30f, 0.33f);

            // Hexagon walls at 60-degree steps; every other side (the three
            // at the room angles) becomes a doorway into a corridor.
            for (int i = 0; i < 6; i++)
            {
                float angle = i * 60f - 180f;
                bool isDoorway = angle == -120f || angle == 0f || angle == 120f;
                var holder = new GameObject(isDoorway
                    ? $"HubDoorway_{angle:F0}" : $"HubWall_{angle:F0}");
                holder.transform.SetParent(hub.transform, false);
                holder.transform.rotation = Quaternion.Euler(0f, angle, 0f);
                holder.transform.position = holder.transform.forward * apothem;

                if (isDoorway)
                {
                    // Walls run to 4.4 m so they meet the hub ceiling at
                    // 4.3 m - the previous 4 m walls left an open ring gap
                    // below the ceiling (visible sky slice, and a hole the
                    // teleport arc could thread).
                    float segW = (wallWidth - DoorWidth) / 2f;
                    foreach (float x in new[] { -(DoorWidth + segW) / 2f, (DoorWidth + segW) / 2f })
                    {
                        CreateWall(holder.transform, "Side",
                            new Vector3(x, 2.2f, 0f), new Vector3(segW, 4.4f, 0.2f), hubWallColor);
                    }
                    CreateWall(holder.transform, "Lintel",
                        new Vector3(0f, (DoorHeight + 4.4f) / 2f, 0f),
                        new Vector3(DoorWidth, 4.4f - DoorHeight, 0.2f), hubWallColor);

                    // Stone portal + recessed warm reveal light + room plaque,
                    // facing the hub interior (holder local -Z). Built by the
                    // same helper as the room doors, so all six doorways are
                    // identical apart from the room's name, icon and accent.
                    // Doorway angles map onto BuildDiscoveryHall's station
                    // angles: -120 -> station 0, 0 -> 1, +120 -> 2.
                    int stationIndex = angle == -120f ? 0 : angle == 0f ? 1 : 2;
                    if (stationIndex < SdgContentLibrary.Stations.Length)
                    {
                        // Re-parented onto its station once the stations
                        // exist (see BuildDiscoveryHall) so it follows
                        // counterbalancing.
                        _hubPlaques[stationIndex] = CreateDoorPortal(holder.transform,
                            SdgContentLibrary.Stations[stationIndex], 0.2f);
                    }

                    // Greenery flanking the opening on the hub side - same
                    // pair at every doorway, so no room is privileged.
                    foreach (float x in new[] { -(DoorWidth / 2f + 0.6f), DoorWidth / 2f + 0.6f })
                    {
                        CreatePlanter(holder.transform, new Vector3(x, 0f, -0.5f));
                    }
                }
                else
                {
                    CreateWall(holder.transform, "Wall",
                        new Vector3(0f, 2.2f, 0f), new Vector3(wallWidth, 4.4f, 0.2f), hubWallColor);
                    // Wainscoting baseboard - a small architectural detail
                    // that reads as "designed" rather than blank gray panels.
                    CreateWornWall(holder.transform, "Baseboard",
                        new Vector3(0f, 0.22f, 0.02f), new Vector3(wallWidth + 0.05f, 0.45f, 0.24f),
                        Color.Lerp(hubWallColor, Color.black, 0.5f));
                }
            }

            // Hub floor disc: procedural radial-ring + room-spoke inlay
            // (PBR surface shader) instead of a flat tint - the showcase
            // piece for "what Unity can do" in the hub.
            CreateRadialHubFloor(hub.transform);
            CreateHubSkylight(hub.transform);
            CreateSdgColorRing(hub.transform);
            CreateReflectionProbe(hub.transform, new Vector3(0f, 1.6f, 0f), 7f);
            CreateAmbientMotes(hub.transform);

            // Colonnade at the six hexagon corners (walls are centered at
            // 60-degree steps, so the corners sit at the 30-degree offsets,
            // clear of every doorway). Near-field vertical geometry is a
            // strong parallax/depth cue in the headset, where the bare
            // walls otherwise read as a flat backdrop.
            CreateColonnade(hub.transform);
            CreateHubGroundShadows(hub.transform);

            // Cool accent light picking out the waterfall (realtime
            // placeholder; bake before Quest trials).
            CreatePointLight(hub.transform, "WaterfallAccentLight",
                new Vector3(0f, 3.2f, -4.6f), new Color(0.6f, 0.8f, 1f), 1.1f, 9f);

            // Stylized waterfall against the solid south wall — the hub's
            // namesake centerpiece. The two sheets scroll downward (the
            // inner one faster), bent by one shared baked flow map so they
            // part around the same ledges and gather into strands
            // (WaterFlowBaker), and the basin flows outward from where they
            // land, all on the GPU via NSFGrant/AnimatedWater.
            var stone = new Color(0.36f, 0.38f, 0.42f);
            CreateWall(hub.transform, "WaterfallMonolith",
                new Vector3(0f, 2f, -5.55f), new Vector3(2.4f, 4f, 0.5f), stone);
            CreateWaterQuad(hub.transform, "WaterSheet",
                new Vector3(0f, 2.05f, -5.28f), new Vector2(1.9f, 3.7f),
                new Color(0.5f, 0.75f, 0.95f, 0.45f), new Vector2(0f, -0.55f), 2.2f, seed: 0f);
            CreateWaterQuad(hub.transform, "WaterSheetInner",
                new Vector3(0f, 1.9f, -5.24f), new Vector2(1.5f, 3.3f),
                new Color(0.65f, 0.85f, 1f, 0.3f), new Vector2(0f, -0.95f), 3.1f, seed: 1f,
                flowOffset: new Vector2(0.2f, 0.05f), topSoftness: 0.25f);
            // Rim top is at y = 0.36 (cylinder height 2 * 0.18); the water
            // disc below must sit above that or the solid rim hides it.
            CreateVisualPrimitive(hub.transform, PrimitiveType.Cylinder, "BasinRim",
                new Vector3(0f, 0.18f, -4.7f), new Vector3(3.4f, 0.18f, 2.4f), stone);
            var pond = CreateVisualPrimitive(hub.transform, PrimitiveType.Cylinder, "BasinWater",
                new Vector3(0f, 0.35f, -4.7f),
                new Vector3(WaterFlowBaker.BasinSize.x, 0.03f, WaterFlowBaker.BasinSize.y),
                Color.white);
            var pondMaterial = AnimatedWaterMaterial(
                new Color(0.5f, 0.75f, 0.95f, 0.55f), new Vector2(0.04f, 0.05f), 1.1f,
                seed: 2f, fallingSheet: false);
            pond.GetComponent<Renderer>().sharedMaterial = pondMaterial;
            // Foam, outflow and rings start where the sheets land.
            WaterFlowBaker.ApplyBasin(pondMaterial);
            CreateWaterfallMist(hub.transform, new Vector3(0f, 0.35f, -4.7f));

            // Spatialized waterfall sound, synthesized at runtime (no audio
            // asset). Hearing the water from the right direction is a huge
            // presence cue in the headset; the source is hub-only and
            // equidistant from the three rooms, so it favors no condition.
            var ambience = new GameObject("WaterfallAmbience");
            ambience.transform.SetParent(hub.transform, false);
            ambience.transform.localPosition = new Vector3(0f, 1.2f, -4.9f);
            ambience.AddComponent<ProceduralAmbience>();

            // Stone benches flanking the basin, angled toward the water -
            // they invite participants to pause in the hub and give the
            // space furniture-scale detail, which headset viewing rewards.
            foreach (float side in new[] { -1f, 1f })
            {
                var bench = new GameObject(side < 0f ? "Bench_L" : "Bench_R");
                bench.transform.SetParent(hub.transform, false);
                bench.transform.localPosition = new Vector3(side * 3.1f, 0f, -3.1f);
                bench.transform.localRotation = Quaternion.Euler(0f, side * 35f, 0f);
                CreateWornWall(bench.transform, "Seat",
                    new Vector3(0f, 0.42f, 0f), new Vector3(1.7f, 0.1f, 0.48f),
                    Color.Lerp(stone, Color.white, 0.15f));
                foreach (float end in new[] { -0.7f, 0.7f })
                {
                    CreateWornWall(bench.transform, "Leg",
                        new Vector3(end, 0.19f, 0f), new Vector3(0.14f, 0.38f, 0.42f),
                        Color.Lerp(stone, Color.black, 0.3f));
                    // Tight and dark where the leg meets the floor.
                    RequestBoxShadow(bench.transform, new Vector3(end, 0f, 0f),
                        new Vector2(0.14f, 0.42f), spread: 0.1f);
                }
                // Wide and soft under the raised seat; the penumbra starts
                // inside the seat's outline, as it would under a skylight.
                RequestBoxShadow(bench.transform, Vector3.zero,
                    new Vector2(1.7f, 0.48f), spread: 0.24f, inset: 0.12f);
            }

            // Low info plinth between spawn and the center; the sign sits
            // below eye level so it never occludes the doorways.
            var plinth = new GameObject("WelcomePlinth");
            plinth.transform.SetParent(hub.transform, false);
            plinth.transform.localPosition = new Vector3(0f, 0f, -0.5f);
            // Spawn is at -Z, so the plinth faces backward toward it.
            plinth.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);

            CreateVisualPrimitive(plinth.transform, PrimitiveType.Cylinder, "Dais",
                new Vector3(0f, 0.03f, 0f), new Vector3(1.6f, 0.03f, 1.6f), FrameColor);
            CreateSolidCube(plinth.transform, "Column",
                new Vector3(0f, 0.5f, 0f), new Vector3(0.12f, 1f, 0.12f), FrameColor);

            var sign = CreateSolidCube(plinth.transform, "Sign",
                new Vector3(0f, 1.1f, 0f), new Vector3(1.5f, 0.6f, 0.04f),
                PanelFaceColor);
            sign.transform.localRotation = Quaternion.Euler(-22f, 0f, 0f);
            CreateText(sign.transform, "UN SDG Discovery Hall\n\n" +
                "Three exhibit rooms lead off this hub. Look closely, explore " +
                "the exhibits, and pick an action for your library.",
                new Vector3(0f, 0f, 0.6f), 0.015f, 34, TextAnchor.MiddleCenter);

            CornerOcclusion.AddToHub(hub.transform);
        }

        /// <summary>Animated translucent water sheet facing the hub center (+Z).</summary>
        private static void CreateWaterQuad(Transform parent, string name,
            Vector3 localPos, Vector2 size, Color color, Vector2 scrollSpeed, float waveSpeed,
            float seed, Vector2 flowOffset = default, float topSoftness = 0f)
        {
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = name;
            Object.DestroyImmediate(quad.GetComponent<Collider>());
            quad.transform.SetParent(parent, false);
            quad.transform.localPosition = localPos;
            quad.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            quad.transform.localScale = new Vector3(size.x, size.y, 1f);
            var material = AnimatedWaterMaterial(color, scrollSpeed, waveSpeed, seed);
            quad.GetComponent<Renderer>().sharedMaterial = material;
            WaterFlowBaker.Apply(material, size, flowOffset, topSoftness);
        }

        /// <summary>
        /// GPU-animated water material (NSFGrant/AnimatedWater). Falls back to
        /// the static translucent shader if the animated one is missing, so
        /// the build never breaks.
        /// </summary>
        private static Material AnimatedWaterMaterial(Color color, Vector2 scrollSpeed,
            float waveSpeed, float seed, bool fallingSheet = true)
        {
            var shader = Shader.Find("NSFGrant/AnimatedWater");
            if (shader == null)
            {
                Debug.LogWarning("[DiscoveryHallBuilder] NSFGrant/AnimatedWater shader " +
                                 "not found; falling back to static water.");
                return TransparentMaterial(color);
            }
            var material = new Material(shader);
            material.SetColor("_Color", color);
            material.SetVector("_ScrollSpeed", new Vector4(scrollSpeed.x, scrollSpeed.y, 0f, 0f));
            material.SetFloat("_WaveSpeed", waveSpeed);
            // Distinct seeds keep the overlapping sheets from lining up
            // into moire; the basin uses the pool mode (no streaks).
            material.SetFloat("_Seed", seed);
            material.SetFloat("_Streaks", fallingSheet ? 1f : 0f);
            material.SetTexture("_NoiseMap", WaterFlowBaker.NoiseTexture());
            return material;
        }

        private static Material TransparentMaterial(Color color)
        {
            var shader = Shader.Find("NSFGrant/UnlitTransparentColor");
            if (shader == null)
            {
                // Fallback keeps the build working, just opaque.
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var fallback = new Material(cube.GetComponent<Renderer>().sharedMaterial)
                {
                    color = color
                };
                Object.DestroyImmediate(cube);
                return fallback;
            }
            var material = new Material(shader);
            material.SetColor("_Color", color);
            return material;
        }

        /// <summary>
        /// Soft shadows where the waterfall basin and the welcome plinth
        /// meet the floor. The hub floor's shader receives no real-time
        /// shadows, so without these both look pasted onto it on every
        /// platform. Hub only, so no room gains anything.
        /// </summary>
        private static void CreateHubGroundShadows(Transform hub)
        {
            var shader = Shader.Find("NSFGrant/ContactShadow");
            if (shader == null)
            {
                Debug.LogWarning("[DiscoveryHallBuilder] NSFGrant/ContactShadow not found; no hub ground shadows.");
                return;
            }

            // Each patch is its object's outline scaled up by 1 / outline,
            // so it is darkest exactly at the edge and gone at the quad's.
            const float outline = 0.8f;
            var edge = new Material(shader) { name = "GroundShadow", enableInstancing = true };
            edge.SetFloat("_Softness", 1f - outline);

            const float hubFloorTop = 0.035f;
            CreateGroundShadow(hub, "BasinShadow", new Vector3(0f, hubFloorTop, -4.7f),
                new Vector2(3.4f, 2.4f) / outline, edge);
            CreateGroundShadow(hub, "PlinthShadow", new Vector3(0f, hubFloorTop, -0.5f),
                new Vector2(1.6f, 1.6f) / outline, edge);

            // The sign over its dais. The desktop gets a real shadow there;
            // headset cameras draw none, so only they see this patch.
            var under = new Material(shader) { name = "SignShadow", enableInstancing = true };
            CreateGroundShadow(hub, "SignShadow", new Vector3(0f, 0.06f, -0.5f),
                new Vector2(1.5f, 0.8f), under).layer = XROnlyVisualLayer;
        }

        /// <summary>One flat, colliderless shadow quad just above <paramref name="floorPos"/>.</summary>
        private static GameObject CreateGroundShadow(Transform parent, string name,
            Vector3 floorPos, Vector2 size, Material material)
        {
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = name;
            Object.DestroyImmediate(quad.GetComponent<Collider>());
            quad.transform.SetParent(parent, false);
            quad.transform.localPosition = floorPos + Vector3.up * 0.004f;
            quad.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            quad.transform.localScale = new Vector3(size.x, size.y, 1f);
            var renderer = quad.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return quad;
        }

        /// <summary>
        /// Hub floor disc using the procedural radial-ring + room-spoke
        /// inlay (NSFGrant/RadialFloor) - a plain CGPROGRAM pass, not a
        /// Standard surface shader (those depend on the Built-in Render
        /// Pipeline's lighting library and fail to compile under URP), so
        /// it renders the pattern correctly under either pipeline but does
        /// not react to the key light/ambient like a Lit floor would.
        /// </summary>
        private static void CreateRadialHubFloor(Transform parent)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = "HubFloor";
            Object.DestroyImmediate(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(0f, 0.02f, 0f);
            go.transform.localScale = new Vector3(13.8f, 0.015f, 13.8f);
            go.GetComponent<Renderer>().sharedMaterial = RadialFloorMaterial();
        }

        private static Material RadialFloorMaterial()
        {
            var shader = Shader.Find("NSFGrant/RadialFloor");
            if (shader == null)
            {
                Debug.LogWarning("[DiscoveryHallBuilder] NSFGrant/RadialFloor shader " +
                                  "not found; using a flat floor tint.");
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var fallback = new Material(cube.GetComponent<Renderer>().sharedMaterial)
                {
                    color = new Color(0.30f, 0.30f, 0.33f)
                };
                Object.DestroyImmediate(cube);
                return fallback;
            }
            var material = new Material(shader);
            material.SetColor("_BaseColor", new Color(0.30f, 0.30f, 0.33f));
            material.SetColor("_RingColor", new Color(0.55f, 0.57f, 0.62f));
            material.SetColor("_SpokeColor", new Color(1f, 0.85f, 0.55f));
            // Matches the -120/0/120 station angles in BuildDiscoveryHall.
            material.SetVector("_SpokeAngles", new Vector4(-120f, 0f, 120f, 0f));
            return material;
        }

        /// <summary>
        /// Pantheon-style glass ceiling: the whole hub ceiling is a
        /// transparent, reflective pane (NSFGrant/GlassCeiling) so the now-
        /// baked sky shows through it, with a brighter emissive "sun" inset
        /// at hub center and a soft additive light shaft (NSFGrant/
        /// LightShaft) falling from it to the floor, lit by a downward fill
        /// light so the beam actually lights the welcome plinth below it.
        /// Environment-only, so it cannot bias the attention measures -
        /// this is the "what can Unity do" centerpiece.
        /// </summary>
        private static void CreateHubSkylight(Transform parent)
        {
            const float ceilingY = 4.3f;
            const float skylightY = ceilingY - 0.15f;

            var ceiling = CreateVisualPrimitive(parent, PrimitiveType.Cylinder, "HubCeiling",
                new Vector3(0f, ceilingY, 0f), new Vector3(13.9f, 0.02f, 13.9f), Color.white);
            ceiling.GetComponent<Renderer>().sharedMaterial = GlassCeilingMaterial();
            // Physical lid: with the room/corridor ceilings sealed, this
            // stops the teleport arc from arcing up through the glass and
            // landing the participant on the void floor outside the hall.
            ceiling.AddComponent<BoxCollider>();

            var skylight = CreateVisualPrimitive(parent, PrimitiveType.Cylinder, "SkylightOculus",
                new Vector3(0f, skylightY, 0f), new Vector3(3.4f, 0.02f, 3.4f), Color.white);
            skylight.GetComponent<Renderer>().sharedMaterial =
                SteadyGlowMaterial(new Color(1f, 0.95f, 0.82f), 2.2f);

            var beam = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            beam.name = "SkylightBeam";
            Object.DestroyImmediate(beam.GetComponent<Collider>());
            beam.transform.SetParent(parent, false);
            beam.transform.localPosition = new Vector3(0f, skylightY * 0.5f, 0f);
            beam.transform.localScale = new Vector3(2.6f, skylightY * 0.5f, 2.6f);
            beam.GetComponent<Renderer>().sharedMaterial = LightShaftMaterial();

            CreatePointLight(parent, "SkylightFill",
                new Vector3(0f, skylightY - 0.2f, 0f), new Color(1f, 0.95f, 0.85f), 1.3f, 9f);
        }

        /// <summary>
        /// Additive light-shaft material (NSFGrant/LightShaft) for the hub
        /// oculus beam. Falls back to a faint static translucent fill if
        /// the shader is missing.
        /// </summary>
        private static Material LightShaftMaterial()
        {
            var shader = Shader.Find("NSFGrant/LightShaft");
            if (shader == null)
            {
                Debug.LogWarning("[DiscoveryHallBuilder] NSFGrant/LightShaft shader " +
                                  "not found; falling back to a static translucent fill.");
                return TransparentMaterial(new Color(1f, 0.95f, 0.82f, 0.12f));
            }
            var material = new Material(shader);
            material.SetColor("_Color", new Color(1f, 0.95f, 0.82f));
            // The desktop post stack blooms it, so keep the source gentle.
            material.SetFloat("_Intensity", 0.9f);
            return material;
        }

        /// <summary>
        /// Transparent, reflective glass material (NSFGrant/GlassCeiling)
        /// for the hub ceiling - samples the nearest reflection probe (see
        /// <see cref="CreateReflectionProbe"/>) so the baked sky shows
        /// through with a Fresnel glint. Falls back to a faint flat
        /// translucent tint if the shader is missing.
        /// </summary>
        private static Material GlassCeilingMaterial()
        {
            var shader = Shader.Find("NSFGrant/GlassCeiling");
            if (shader == null)
            {
                Debug.LogWarning("[DiscoveryHallBuilder] NSFGrant/GlassCeiling shader " +
                                  "not found; using a faint static translucent ceiling.");
                return TransparentMaterial(new Color(0.75f, 0.85f, 0.95f, 0.22f));
            }
            return new Material(shader);
        }

        /// <summary>
        /// Realtime reflection probe at the hub center so the radial floor
        /// (and every other Standard-shaded primitive in the room) picks up
        /// real environment reflections. Refreshes once on scene start
        /// (OnAwake) rather than every frame, since the hub is static - a
        /// genuine reflection capture for the cost of a single bake.
        /// Revisit alongside the other realtime lights at the URP/baked-GI
        /// migration (docs/AESTHETICS_PLAN.md Part D).
        /// </summary>
        private static void CreateReflectionProbe(Transform parent, Vector3 localPos, float radius)
        {
            var go = new GameObject("HubReflectionProbe");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var probe = go.AddComponent<ReflectionProbe>();
            probe.mode = UnityEngine.Rendering.ReflectionProbeMode.Realtime;
            probe.refreshMode = UnityEngine.Rendering.ReflectionProbeRefreshMode.OnAwake;
            probe.resolution = 128;
            probe.size = new Vector3(radius * 2f, 5f, radius * 2f);
            probe.intensity = 0.6f;
        }

        // The official UN SDG color wheel, goals 1-17 in order.
        private static readonly string[] SdgWheelHex =
        {
            "#E5243B", "#DDA63A", "#4C9F38", "#C5192D", "#FF3A21", "#26BDE2",
            "#FCC30B", "#A21942", "#FD6925", "#DD1367", "#FD9D24", "#BF8B2E",
            "#3F7E44", "#0A97D9", "#56C02B", "#00689D", "#19486A"
        };

        /// <summary>
        /// The UN SDG color wheel as a slowly rotating ring of 17 glowing
        /// segments encircling the skylight beam above the welcome plinth -
        /// the hall's thematic signature, visible from anywhere in the hub.
        /// Colliderless, AttentionTarget-free, and centered in the hub
        /// (equidistant from all three rooms), so like the waterfall it
        /// cannot bias the attention measures; the rotation is a single
        /// transform Rotate per frame (see SlowRotator).
        /// </summary>
        private static void CreateSdgColorRing(Transform parent)
        {
            var ring = new GameObject("SdgColorRing");
            ring.transform.SetParent(parent, false);
            ring.transform.localPosition = new Vector3(0f, 3.0f, 0f);
            ring.AddComponent<SlowRotator>();

            // Skylight beam radius is 1.3; the ring circles just outside it.
            const float radius = 1.85f;
            float step = 360f / SdgWheelHex.Length;
            for (int i = 0; i < SdgWheelHex.Length; i++)
            {
                ColorUtility.TryParseHtmlString(SdgWheelHex[i], out Color goalColor);
                var segment = GameObject.CreatePrimitive(PrimitiveType.Cube);
                segment.name = $"Goal{i + 1:00}";
                Object.DestroyImmediate(segment.GetComponent<Collider>());
                segment.transform.SetParent(ring.transform, false);
                segment.transform.localRotation = Quaternion.Euler(0f, i * step, 0f);
                segment.transform.localPosition =
                    segment.transform.localRotation * (Vector3.forward * radius);
                // Long axis tangent to the circle; short gaps read as joints.
                segment.transform.localScale = new Vector3(0.6f, 0.07f, 0.12f);
                segment.GetComponent<Renderer>().sharedMaterial =
                    SteadyGlowMaterial(goalColor, 1.15f);
            }
        }

        /// <summary>
        /// Potted tree (see ProceduralPlanter): generated ceramic pot,
        /// branching trunk and stylized leaf-card crown. Identical at every
        /// placement - the pair at each doorway is mirrored so it frames the
        /// opening symmetrically. <paramref name="faceZ"/> is the planter's
        /// lit side: -1 when visitors approach from the parent's -Z (hub
        /// doorways), +1 from +Z (room entrances). Colliderless so it can
        /// never trap the CharacterController or catch gaze rays.
        /// </summary>
        private static void CreatePlanter(Transform parent, Vector3 localPos, float faceZ = -1f)
        {
            var planter = ProceduralPlanter.Create(parent, localPos, mirror: localPos.x > 0f,
                                                   yawDegrees: faceZ < 0f ? 0f : 180f);
            // Everywhere, not just the headset: the stylized tree shaders
            // cast no real-time shadow of their own.
            RequestContactShadow(planter.transform, 0.46f, xrOnly: false);
        }

        // ---------------------------------------------------- contact shadows

        /// <summary>Layer only headset cameras draw (named in TagManager).</summary>
        private const int XROnlyVisualLayer = 29;

        /// <summary>One queued patch. Sizes are meters in the anchor's own axes.</summary>
        private struct ContactShadowRequest
        {
            public Transform Anchor;
            public Vector3 Offset;   // patch center, anchor-local
            public Vector2 Size;     // full quad width (x) and depth (z)
            public Vector2 Core;     // box core / quad size; zero = ellipse
            public bool XrOnly;
        }

        private static readonly List<ContactShadowRequest> _contactShadows =
            new List<ContactShadowRequest>();
        // One material per patch shape, so equal patches draw instanced.
        private static readonly Dictionary<Vector2, Material> _contactShadowMaterials =
            new Dictionary<Vector2, Material>();

        /// <summary>
        /// Queue a soft round contact shadow under <paramref name="anchor"/>,
        /// built once the floors exist (<see cref="CreateContactShadows"/>).
        /// <paramref name="xrOnly"/>: only headset cameras (which render
        /// without real-time shadows) draw the patch. Leave it false for
        /// anything in the hub or a room corner: the hub floor's shader
        /// receives no shadows, and a room's ceiling already shades its whole
        /// floor from the overhead light, so the desktop shows none there.
        /// </summary>
        private static void RequestContactShadow(Transform anchor, float radius, bool xrOnly)
        {
            _contactShadows.Add(new ContactShadowRequest
            {
                Anchor = anchor,
                Size = Vector2.one * (radius * 2f),
                XrOnly = xrOnly
            });
        }

        /// <summary>
        /// Queue a soft rectangular contact shadow, on both platforms, for an
        /// object whose floor outline is <paramref name="footprint"/> (x, z).
        /// It fades out <paramref name="spread"/> meters beyond the outline,
        /// starting <paramref name="inset"/> meters inside it (0 for objects
        /// that touch the floor, more for raised ones).
        /// </summary>
        private static void RequestBoxShadow(Transform anchor, Vector3 offset,
            Vector2 footprint, float spread, float inset = 0f)
        {
            Vector2 size = footprint + Vector2.one * (spread * 2f);
            Vector2 core = footprint - Vector2.one * (inset * 2f);
            _contactShadows.Add(new ContactShadowRequest
            {
                Anchor = anchor,
                Offset = offset,
                Size = size,
                Core = new Vector2(Mathf.Max(core.x, 0f) / size.x, Mathf.Max(core.y, 0f) / size.y)
            });
        }

        /// <summary>
        /// One NSFGrant/ContactShadow quad per request, laid on the highest
        /// floor surface it overlaps and parented to its object (so it
        /// follows counterbalancing). Colliderless; no shadow casting of its
        /// own.
        /// </summary>
        private static void CreateContactShadows()
        {
            var shader = Shader.Find("NSFGrant/ContactShadow");
            if (shader == null)
            {
                Debug.LogWarning("[DiscoveryHallBuilder] NSFGrant/ContactShadow not found; no contact shadows.");
                return;
            }

            // Floors are flat renderers, and the visible ones (hub floor,
            // room platforms, carpet runners) are colliderless tints a few
            // cm above the floor collider - so measure renderers, not
            // physics, or the patch ends up hidden under the tint.
            var floors = new List<MeshFilter>();
            foreach (var r in Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
            {
                Bounds b = r.bounds;
                var filter = r.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null &&
                    b.size.y < 0.08f && Mathf.Max(b.size.x, b.size.z) > 1f)
                {
                    floors.Add(filter);
                }
            }

            foreach (var request in _contactShadows)
            {
                Transform anchor = request.Anchor;
                Vector3 p = anchor.TransformPoint(request.Offset);
                float floorY = p.y;
                bool found = false;
                foreach (var floor in floors)
                {
                    float top = floor.GetComponent<MeshRenderer>().bounds.max.y;
                    if (top <= p.y + 0.1f && (!found || top > floorY) &&
                        PatchOverlapsFloor(request, floor))
                    {
                        floorY = top;
                        found = true;
                    }
                }

                var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
                quad.name = "ContactShadow";
                Object.DestroyImmediate(quad.GetComponent<Collider>());
                // Lying flat, turned with its object: quad x/y = anchor x/z.
                quad.transform.SetPositionAndRotation(
                    new Vector3(p.x, floorY + 0.004f, p.z),
                    anchor.rotation * Quaternion.Euler(90f, 0f, 0f));
                quad.transform.localScale = new Vector3(request.Size.x, request.Size.y, 1f);
                quad.transform.SetParent(anchor, true);
                var renderer = quad.GetComponent<MeshRenderer>();
                renderer.sharedMaterial = ContactShadowMaterial(shader, request.Core);
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                if (request.XrOnly)
                {
                    quad.layer = XROnlyVisualLayer;
                }
            }
        }

        private static Material ContactShadowMaterial(Shader shader, Vector2 core)
        {
            if (!_contactShadowMaterials.TryGetValue(core, out Material material))
            {
                material = new Material(shader) { name = "ContactShadow", enableInstancing = true };
                material.SetVector("_Core", core);
                _contactShadowMaterials.Add(core, material);
            }
            return material;
        }

        /// <summary>
        /// Whether any of the patch lies over the floor piece, tested on a
        /// 5x5 grid in the floor's own space. World bounds are not enough:
        /// the room platforms are ellipses, so their bounds also cover the
        /// room corners, and a pilaster's patch would hang above the lower
        /// hall floor it actually stands on.
        /// </summary>
        private static bool PatchOverlapsFloor(ContactShadowRequest request, MeshFilter floor)
        {
            Bounds mesh = floor.sharedMesh.bounds;
            bool round = floor.sharedMesh.name.StartsWith("Cylinder");
            for (int i = 0; i < 25; i++)
            {
                var sample = new Vector3((i % 5 / 4f - 0.5f) * request.Size.x, 0f,
                                         (i / 5 / 4f - 0.5f) * request.Size.y);
                Vector3 local = floor.transform.InverseTransformPoint(
                    request.Anchor.TransformPoint(request.Offset + sample)) - mesh.center;
                float x = local.x / mesh.extents.x;
                float z = local.z / mesh.extents.z;
                if (round ? x * x + z * z <= 1f : Mathf.Abs(x) <= 1f && Mathf.Abs(z) <= 1f)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Six columns at the hexagon corners (30-degree offsets from the
        /// wall centers, so none stands in a doorway): base, shaft, warm
        /// glowing capital ring echoing the doorway trim, and cap. The
        /// shaft keeps its collider - it's architecture, and the smooth-
        /// locomotion CharacterController should collide with it like a
        /// wall. Identical at all six corners: adds VR depth/parallax
        /// without privileging any room.
        /// </summary>
        private static void CreateColonnade(Transform parent)
        {
            var stone = new Color(0.34f, 0.35f, 0.39f);
            var warmTrim = new Color(1f, 0.93f, 0.78f);
            const float cornerRadius = 6.45f;

            for (int i = 0; i < 6; i++)
            {
                float angle = i * 60f - 150f;
                var column = new GameObject($"HubColumn_{angle:F0}");
                column.transform.SetParent(parent, false);
                column.transform.localRotation = Quaternion.Euler(0f, angle, 0f);
                column.transform.localPosition =
                    Quaternion.Euler(0f, angle, 0f) * (Vector3.forward * cornerRadius);
                RequestContactShadow(column.transform, 0.55f, xrOnly: false);

                CreateVisualPrimitive(column.transform, PrimitiveType.Cylinder, "Base",
                    new Vector3(0f, 0.05f, 0f), new Vector3(0.56f, 0.05f, 0.56f),
                    Color.Lerp(stone, Color.black, 0.35f));

                // Shaft keeps the primitive's collider (walkable-space geometry).
                var shaft = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                shaft.name = "Shaft";
                shaft.transform.SetParent(column.transform, false);
                shaft.transform.localPosition = new Vector3(0f, 1.95f, 0f);
                shaft.transform.localScale = new Vector3(0.34f, 1.9f, 0.34f);
                ApplyColor(shaft, stone);

                var ring = CreateVisualPrimitive(column.transform, PrimitiveType.Cylinder, "CapitalRing",
                    new Vector3(0f, 3.9f, 0f), new Vector3(0.46f, 0.03f, 0.46f), Color.white);
                ring.GetComponent<Renderer>().sharedMaterial = SteadyGlowMaterial(warmTrim, 1.2f);

                CreateVisualPrimitive(column.transform, PrimitiveType.Cylinder, "Cap",
                    new Vector3(0f, 3.99f, 0f), new Vector3(0.52f, 0.05f, 0.52f),
                    Color.Lerp(stone, Color.black, 0.35f));
            }
        }

        /// <summary>
        /// Slow, sparse warm motes drifting up through the hub. Pure
        /// atmosphere - no AttentionTarget, so it carries no gaze-data
        /// weight and cannot confound the study measures.
        /// </summary>
        private static void CreateAmbientMotes(Transform parent)
        {
            var go = new GameObject("AmbientMotes");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(0f, 0.15f, 0f);

            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(9f, 15f);
            main.startSpeed = 0f;
            main.startSize = new ParticleSystem.MinMaxCurve(0.025f, 0.06f);
            main.startColor = new Color(1f, 0.92f, 0.72f, 1f);
            main.maxParticles = 60;
            main.simulationSpace = ParticleSystemSimulationSpace.World;

            var emission = ps.emission;
            emission.rateOverTime = 3.5f;

            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(11f, 0.1f, 11f);

            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.World;
            vel.y = new ParticleSystem.MinMaxCurve(0.12f, 0.28f);
            vel.x = new ParticleSystem.MinMaxCurve(-0.05f, 0.05f);
            vel.z = new ParticleSystem.MinMaxCurve(-0.05f, 0.05f);

            var colorOverLifetime = ps.colorOverLifetime;
            colorOverLifetime.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(1f, 0.88f, 0.6f), 0f),
                    new GradientColorKey(new Color(1f, 0.95f, 0.8f), 1f)
                },
                new[]
                {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(0.55f, 0.25f),
                    new GradientAlphaKey(0.55f, 0.75f),
                    new GradientAlphaKey(0f, 1f)
                });
            colorOverLifetime.color = grad;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.sharedMaterial = ParticleMaterial(additive: true);
        }

        /// <summary>
        /// Light spray rising off the waterfall basin - short-lived
        /// particles bursting gently up and falling back under light
        /// gravity, so the water feature reads as actually striking water.
        /// </summary>
        private static void CreateWaterfallMist(Transform parent, Vector3 localPos)
        {
            var go = new GameObject("WaterfallMist");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            // Cone shape emits along local +Z by default; this rotation
            // points that axis straight up.
            go.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);

            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.6f, 1.1f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.4f, 1.0f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.03f, 0.07f);
            main.startColor = new Color(0.85f, 0.93f, 1f, 0.8f);
            main.gravityModifier = 0.6f;
            main.maxParticles = 40;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;

            var emission = ps.emission;
            emission.rateOverTime = 18f;

            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 25f;
            shape.radius = 0.6f;

            var colorOverLifetime = ps.colorOverLifetime;
            colorOverLifetime.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(0.7f, 0.3f),
                    new GradientAlphaKey(0f, 1f)
                });
            colorOverLifetime.color = grad;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.sharedMaterial = ParticleMaterial(additive: true);
        }

        private static Texture2D _plasterTexture;
        private static Texture2D _terrazzoTexture;

        // Hub doorway plaques by station index, re-parented onto their
        // stations once built. Reset at the start of every build.
        private static readonly Transform[] _hubPlaques = new Transform[3];

        /// <summary>
        /// Subtle plaster/panel detail texture for walls: fine deterministic
        /// grain, a soft low-frequency mottle, and faint horizontal seam
        /// lines. Baked on the CPU (works under -nographics, same as the
        /// skybox bake), saved as a project asset, tileable in both axes.
        /// It's a near-white multiplier, so authored wall colors survive.
        /// </summary>
        private static Texture2D PlasterTexture()
        {
            if (_plasterTexture != null)
            {
                return _plasterTexture;
            }

            const int size = 256;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float grain = Hash01(x, y, 11);
                    float mottle = TileableValueNoise(x, y, size, 32, 23);
                    float v = 1f - 0.030f * grain - 0.045f * mottle;
                    // Faint horizontal panel seams (two per tile).
                    int seam = y % (size / 2);
                    if (seam < 2)
                    {
                        v *= 0.93f;
                    }
                    byte b = (byte)Mathf.RoundToInt(Mathf.Clamp01(v) * 255f);
                    pixels[y * size + x] = new Color32(b, b, b, 255);
                }
            }
            _plasterTexture = SaveBakedTexture("DiscoveryHallPlaster", pixels, size);
            return _plasterTexture;
        }

        /// <summary>
        /// Terrazzo floor-tile texture: speckled stone chips over a light
        /// ground with a grout border, so one texture repeat reads as one
        /// floor tile. Deterministic, tileable (chip distances wrap), baked
        /// on the CPU and saved as a project asset.
        /// </summary>
        private static Texture2D TerrazzoTexture()
        {
            if (_terrazzoTexture != null)
            {
                return _terrazzoTexture;
            }

            const int size = 256;
            const int chipCount = 130;
            // Deterministic chip field: position, radius and tone all come
            // from the chip index, so every build bakes the same floor.
            var chipX = new int[chipCount];
            var chipY = new int[chipCount];
            var chipR = new float[chipCount];
            var chipTone = new float[chipCount];
            for (int i = 0; i < chipCount; i++)
            {
                chipX[i] = (int)(Hash01(i, 71, 5) * size);
                chipY[i] = (int)(Hash01(i, 137, 7) * size);
                chipR[i] = 1.5f + Hash01(i, 211, 9) * 2.6f;
                // Mostly darker chips, a few brighter quartz flecks.
                chipTone[i] = Hash01(i, 307, 13) < 0.8f
                    ? 0.74f + Hash01(i, 401, 17) * 0.14f
                    : 1.04f + Hash01(i, 401, 17) * 0.05f;
            }

            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float v = 0.97f - 0.030f * Hash01(x, y, 31);

                    for (int i = 0; i < chipCount; i++)
                    {
                        // Wrapped distances keep the tile seamless.
                        float dx = Mathf.Abs(x - chipX[i]);
                        float dy = Mathf.Abs(y - chipY[i]);
                        dx = Mathf.Min(dx, size - dx);
                        dy = Mathf.Min(dy, size - dy);
                        if (dx * dx + dy * dy < chipR[i] * chipR[i])
                        {
                            v = chipTone[i];
                            break;
                        }
                    }

                    // Grout border - one line per tile edge (wraps).
                    if (x < 2 || y < 2)
                    {
                        v = 0.80f;
                    }
                    byte b = (byte)Mathf.RoundToInt(Mathf.Clamp01(v) * 255f);
                    pixels[y * size + x] = new Color32(b, b, b, 255);
                }
            }
            _terrazzoTexture = SaveBakedTexture("DiscoveryHallTerrazzo", pixels, size);
            return _terrazzoTexture;
        }

        /// <summary>Deterministic per-coordinate hash in [0, 1] (same mixing as the sky dither).</summary>
        internal static float Hash01(int x, int y, int seed)
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + seed * 2246822519);
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h >> 8) & 0xFFFF) / 65535f;
        }

        /// <summary>
        /// Smooth value noise in [0, 1] at (x, y) in cells, repeating every
        /// periodX by periodY cells. For x, y >= 0.
        /// </summary>
        internal static float PeriodicNoise(float x, float y, int periodX, int periodY, int seed)
        {
            int x0 = Mathf.FloorToInt(x);
            int y0 = Mathf.FloorToInt(y);
            float tx = Mathf.SmoothStep(0f, 1f, x - x0);
            float ty = Mathf.SmoothStep(0f, 1f, y - y0);
            int x1 = (x0 + 1) % periodX;
            int y1 = (y0 + 1) % periodY;
            x0 %= periodX;
            y0 %= periodY;
            return Mathf.Lerp(
                Mathf.Lerp(Hash01(x0, y0, seed), Hash01(x1, y0, seed), tx),
                Mathf.Lerp(Hash01(x0, y1, seed), Hash01(x1, y1, seed), tx), ty);
        }

        /// <summary>
        /// Smooth tileable value noise: hash values on a coarse grid,
        /// bilinearly interpolated, grid indices wrapped so the result
        /// tiles. cellCount must divide size.
        /// </summary>
        private static float TileableValueNoise(int x, int y, int size, int cellCount, int seed)
        {
            float cell = (float)size / cellCount;
            float fx = x / cell;
            float fy = y / cell;
            int x0 = Mathf.FloorToInt(fx);
            int y0 = Mathf.FloorToInt(fy);
            float tx = Mathf.SmoothStep(0f, 1f, fx - x0);
            float ty = Mathf.SmoothStep(0f, 1f, fy - y0);
            int x1 = (x0 + 1) % cellCount;
            int y1 = (y0 + 1) % cellCount;
            x0 %= cellCount;
            y0 %= cellCount;
            float a = Mathf.Lerp(Hash01(x0, y0, seed), Hash01(x1, y0, seed), tx);
            float b = Mathf.Lerp(Hash01(x0, y1, seed), Hash01(x1, y1, seed), tx);
            return Mathf.Lerp(a, b, ty);
        }

        /// <summary>Writes a baked grayscale texture to Assets/StudyContent and returns it.</summary>
        private static Texture2D SaveBakedTexture(string name, Color32[] pixels, int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true) { name = name };
            tex.SetPixels32(pixels);
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Trilinear;
            tex.Apply();

            System.IO.Directory.CreateDirectory("Assets/StudyContent");
            string path = $"Assets/StudyContent/{name}.asset";
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(tex, path);
            return tex;
        }

        private static Texture2D _softDotTexture;

        /// <summary>Soft radial-falloff sprite, built once and shared by every particle material.</summary>
        private static Texture2D SoftDotTexture()
        {
            if (_softDotTexture != null)
            {
                return _softDotTexture;
            }

            const int size = 32;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = "NSFGrant_SoftDot" };
            var pixels = new Color32[size * size];
            float center = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dist = Vector2.Distance(new Vector2(x, y), new Vector2(center, center)) / center;
                    float a = Mathf.Clamp01(1f - dist);
                    a *= a;
                    pixels[y * size + x] = new Color(1f, 1f, 1f, a);
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply();
            _softDotTexture = tex;
            return tex;
        }

        /// <summary>Soft circular particle material; additive glow or alpha-blended.</summary>
        private static Material ParticleMaterial(bool additive)
        {
            // NOT the legacy "Particles/Additive" / "Mobile/Particles/Additive":
            // those are Built-in-pipeline only and render as magenta squares
            // under URP. NSFGrant/ParticleSoft is pipeline-independent.
            var shader = Shader.Find("NSFGrant/ParticleSoft");
            if (shader == null)
            {
                shader = Shader.Find("Sprites/Default");
            }
            var material = new Material(shader);
            if (material.HasProperty("_SrcBlend"))
            {
                material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                material.SetFloat("_DstBlend", (float)(additive
                    ? UnityEngine.Rendering.BlendMode.One
                    : UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha));
            }
            if (material.HasProperty("_MainTex"))
            {
                material.mainTexture = SoftDotTexture();
            }
            return material;
        }

        /// <summary>
        /// Decorative primitive: its collider is removed so it never
        /// intercepts gaze rays or clicks meant for AOI colliders.
        /// </summary>
        private static GameObject CreateVisualPrimitive(Transform parent, PrimitiveType type,
            string name, Vector3 localPos, Vector3 localScale, Color color)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = localScale;
            ApplyColor(go, color);
            return go;
        }

        private static GameObject CreateVisualCube(Transform parent, string name,
            Vector3 localPos, Vector3 localScale, Color color)
        {
            return CreateVisualPrimitive(parent, PrimitiveType.Cube, name,
                localPos, localScale, color);
        }

        /// <summary>
        /// Sign post / stand / backing board the player must not walk
        /// through: a cube that KEEPS its box collider so the desktop and
        /// smooth-locomotion CharacterControllers (and the teleport arc)
        /// stop at it. Carries no AttentionTarget, so gaze lands on it as
        /// plain scenery, never as an area of interest.
        /// </summary>
        private static GameObject CreateSolidCube(Transform parent, string name,
            Vector3 localPos, Vector3 localScale, Color color)
        {
            var go = CreateVisualCube(parent, name, localPos, localScale, color);
            go.AddComponent<BoxCollider>();
            return go;
        }

        /// <summary>
        /// Unlit textured quad (colliderless), facing the station's readable
        /// +Z side. Returns null (with a hint) when the texture is missing.
        /// </summary>
        private static GameObject CreateTexturedQuad(Transform parent, string fileName,
            string name, Vector3 localPos, Vector2 size)
        {
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(
                $"{TexturesDir}/{fileName}");
            if (texture == null)
            {
                Debug.Log($"[DiscoveryHallBuilder] Texture {fileName} not found - run " +
                          "NSF Grant > Download SDG Media Assets and rebuild the scene.");
                return null;
            }

            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = name;
            Object.DestroyImmediate(quad.GetComponent<Collider>());
            quad.transform.SetParent(parent, false);
            quad.transform.localPosition = localPos;
            quad.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            quad.transform.localScale = new Vector3(size.x, size.y, 1f);

            var unlit = Shader.Find("Universal Render Pipeline/Unlit");
            if (unlit == null)
            {
                unlit = Shader.Find("Unlit/Texture");
            }
            var material = new Material(unlit) { mainTexture = texture };
            quad.GetComponent<Renderer>().sharedMaterial = material;
            return quad;
        }

        private static QuizDefinition CreateQuizAsset()
        {
            // IRB 26-285 approved SDG Knowledge Test (R1-R3 pre, K1-K3 pre
            // and post). StudyIntake runs ApprovedInstruments directly; the
            // asset keeps the Inspector reference in step with it.
            var quiz = ApprovedInstruments.KnowledgeTest();

            System.IO.Directory.CreateDirectory("Assets/StudyContent");
            const string assetPath = "Assets/StudyContent/SdgKnowledgeQuiz.asset";
            AssetDatabase.DeleteAsset(assetPath);
            AssetDatabase.CreateAsset(quiz, assetPath);
            return quiz;
        }

        /// <summary>
        /// Seeds the value-ranking task. The four values are PLACEHOLDERS the
        /// content team should confirm/replace (edit the asset or this method);
        /// the prompt and values are data so no code change is needed.
        /// </summary>
        private static ValueRankingDefinition CreateValueRankingAsset()
        {
            var ranking = ScriptableObject.CreateInstance<ValueRankingDefinition>();
            ranking.rankingId = "sdg_values";
            ranking.prompt =
                "After exploring the hall: which of these matters most to you for " +
                "libraries advancing the UN SDGs? Rank from most (1) to least (4) important.";
            ranking.values = new[]
            {
                "Quality education & lifelong learning (SDG 4)",
                "Sustainable, inclusive communities (SDG 11)",
                "Urgent climate action (SDG 13)",
                "Equitable access for everyone"
            };

            System.IO.Directory.CreateDirectory("Assets/StudyContent");
            const string assetPath = "Assets/StudyContent/SdgValueRanking.asset";
            AssetDatabase.DeleteAsset(assetPath);
            AssetDatabase.CreateAsset(ranking, assetPath);
            return ranking;
        }

        private static void AddAttentionTarget(GameObject go, string id,
            AttentionTarget.ContentFormat format, string stationId)
        {
            var target = go.AddComponent<AttentionTarget>();
            var so = new SerializedObject(target);
            so.FindProperty("targetId").stringValue = id;
            so.FindProperty("format").enumValueIndex = (int)format;
            so.FindProperty("stationId").stringValue = stationId;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void ApplyColor(GameObject go, Color color)
        {
            var renderer = go.GetComponent<Renderer>();
            var material = new Material(renderer.sharedMaterial);
            // If the scene is built before URP is picked up, primitives come
            // with the Built-in "Standard" shader, which renders magenta under
            // URP. Force URP Lit whenever a pipeline is active. Set the shader
            // before the color: .color/.mainTexture map to _BaseColor/_BaseMap
            // on URP Lit.
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null &&
                material.shader.name == "Standard")
            {
                var urpLit = Shader.Find("Universal Render Pipeline/Lit");
                if (urpLit != null)
                {
                    material.shader = urpLit;
                }
            }
            material.color = color;
            if (material.HasProperty("_Smoothness"))
            {
                // URP Lit defaults to 0.5, which put glossy highlights on
                // plaster and stone. Keep surfaces matte.
                material.SetFloat("_Smoothness", 0.15f);
            }
            renderer.sharedMaterial = material;
        }

        /// <summary>Floating title text above an object.</summary>
        private static void CreateLabel(Transform parent, string text, Vector3 localPos,
            float size, int maxLineChars)
        {
            var mesh = CreateTextMesh(parent, localPos, size);
            SetAnchor(mesh, TextAnchor.LowerCenter);
            mesh.text = Wrap(text, maxLineChars);
        }

        /// <summary>Wrapped white text at an explicit local position.</summary>
        private static void CreateText(Transform parent, string text, Vector3 localPos,
            float size, int maxLineChars, TextAnchor anchor)
        {
            var mesh = CreateTextMesh(parent, localPos, size);
            SetAnchor(mesh, anchor);
            mesh.text = Wrap(text, maxLineChars);
        }

        /// <summary>Body copy centered on the front face of a scaled panel primitive.</summary>
        private static void CreateBodyText(Transform parent, string text, float size,
            int maxLineChars)
        {
            // Stations face the visitor along local +Z, so the readable face
            // of each panel is its +Z side.
            var mesh = CreateTextMesh(parent, new Vector3(0f, 0f, 0.51f), size);
            SetAnchor(mesh, TextAnchor.MiddleCenter);
            mesh.text = Wrap(text, maxLineChars);
        }

        /// <summary>
        /// TextMesh has no word wrapping; long lines render meters wide and
        /// collide with neighboring stations. Re-break each line on word
        /// boundaries so no line exceeds the panel's character budget.
        /// </summary>
        /// <summary>Breaks words longer than a line (URLs) into line-sized pieces.</summary>
        private static IEnumerable<string> SplitLongWords(string[] words, int maxLineChars)
        {
            foreach (string word in words)
            {
                for (int i = 0; i < word.Length; i += maxLineChars)
                {
                    yield return word.Substring(i, Mathf.Min(maxLineChars, word.Length - i));
                }
                if (word.Length == 0)
                {
                    yield return word;
                }
            }
        }

        private static string Wrap(string text, int maxLineChars)
        {
            var result = new System.Text.StringBuilder();
            foreach (string line in text.Split('\n'))
            {
                int lineLength = 0;
                foreach (string word in SplitLongWords(line.Split(' '), maxLineChars))
                {
                    if (lineLength > 0 && lineLength + 1 + word.Length > maxLineChars)
                    {
                        result.Append('\n');
                        lineLength = 0;
                    }
                    else if (lineLength > 0)
                    {
                        result.Append(' ');
                        lineLength++;
                    }
                    result.Append(word);
                    lineLength += word.Length;
                }
                result.Append('\n');
            }
            return result.ToString().TrimEnd('\n');
        }

        /// <summary>
        /// World-space text via TextMeshPro (signed-distance-field), which
        /// stays crisp at any distance in a headset where legacy TextMesh
        /// bitmap text looked soft and aliased. Sizes are calibrated to the
        /// old TextMesh (fontSize 48 x characterSize) so every sign keeps
        /// exactly the same line height and layout: measured TMP fontSize
        /// = 48 x size matches line and glyph height to 4 decimals. Line
        /// breaks still come from Wrap() (no TMP auto-wrap), so layouts are
        /// deterministic and identical across rooms. TMP's SDF shader is
        /// depth-tested (text no longer needs NSFGrant/TextOccluded) and
        /// single-pass-instanced safe.
        /// </summary>
        private static TMPro.TextMeshPro CreateTextMesh(Transform parent, Vector3 localPos, float size)
        {
            var go = new GameObject("Text");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            // Stations face the visitor along local +Z; flip the text so it
            // reads correctly from that side.
            go.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            // Counteract parent scaling so text is not distorted.
            Vector3 lossy = parent.lossyScale;
            go.transform.localScale = new Vector3(
                lossy.x != 0f ? 1f / lossy.x : 1f,
                lossy.y != 0f ? 1f / lossy.y : 1f,
                lossy.z != 0f ? 1f / lossy.z : 1f);

            var mesh = go.AddComponent<TMPro.TextMeshPro>();
            mesh.font = TMPro.TMP_Settings.defaultFontAsset;
            mesh.fontSize = 48f * size;
            mesh.color = Color.white;
            mesh.richText = false;
            mesh.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
            mesh.overflowMode = TMPro.TextOverflowModes.Overflow;
            // Zero-size rect: the alignment point sits exactly at the
            // transform, reproducing TextMesh's anchor semantics.
            mesh.rectTransform.sizeDelta = Vector2.zero;
            var renderer = go.GetComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return mesh;
        }

        /// <summary>Maps a TextMesh-style anchor onto TMP alignment + pivot.</summary>
        private static void SetAnchor(TMPro.TextMeshPro mesh, TextAnchor anchor)
        {
            TMPro.TextAlignmentOptions a;
            Vector2 pivot;
            switch (anchor)
            {
                case TextAnchor.UpperLeft:    a = TMPro.TextAlignmentOptions.TopLeft;     pivot = new Vector2(0f, 1f); break;
                case TextAnchor.UpperCenter:  a = TMPro.TextAlignmentOptions.Top;         pivot = new Vector2(0.5f, 1f); break;
                case TextAnchor.UpperRight:   a = TMPro.TextAlignmentOptions.TopRight;    pivot = new Vector2(1f, 1f); break;
                case TextAnchor.MiddleLeft:   a = TMPro.TextAlignmentOptions.Left;        pivot = new Vector2(0f, 0.5f); break;
                case TextAnchor.MiddleRight:  a = TMPro.TextAlignmentOptions.Right;       pivot = new Vector2(1f, 0.5f); break;
                case TextAnchor.LowerLeft:    a = TMPro.TextAlignmentOptions.BottomLeft;  pivot = new Vector2(0f, 0f); break;
                case TextAnchor.LowerCenter:  a = TMPro.TextAlignmentOptions.Bottom;      pivot = new Vector2(0.5f, 0f); break;
                case TextAnchor.LowerRight:   a = TMPro.TextAlignmentOptions.BottomRight; pivot = new Vector2(1f, 0f); break;
                default:                      a = TMPro.TextAlignmentOptions.Center;      pivot = new Vector2(0.5f, 0.5f); break;
            }
            mesh.alignment = a;
            mesh.rectTransform.pivot = pivot;
        }
    }
}
