#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Batch-only smoke coverage for the revised physical wheel mounts.
    // The production motor is disabled solely to exercise native WheelColliders
    // with bounded direct torque. No gameplay input or handling claim is made.
    public static class AarisVehicleRollingQA
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        const float Dt = .02f, SpeedTarget = 3f, SteeringDegrees = 12f;
        const int PhaseSteps = 150;
        static readonly Type Fixture = typeof(AarisVehicleFleetVisualQA);
        static readonly string[] Ids = { "Hatchback", "SUV", "GT", "Utility" };
        static readonly int[] Paints = { 0, 2, 3, 5 };
        static Report report;
        static AarisVehicleWorld world;
        static GameObject root, floor;
        static BoxCollider floorCollider;
        static object oldEvidence, oldFloor, factoryEvidence;
        static bool running, fixtureBound;
        static string directory;

        [Serializable] sealed class Report
        {
            public string result = "RUNNING", unity, graphicsApi;
            public string scope = "Native Editor smoke test of four production cars after the existing 160 x 0.02 s factory settle. The production motor is disabled; bounded direct torque and front steering drive its actual four WheelColliders. Every native step checks floor support, rigidbody orientation, physical shell clearance and production wheel-visual synchronization. This is not gameplay input, production drivetrain/anti-roll/handling coverage, mobile performance or GPU evidence. No scene, asset or project setting is saved.";
            public string contactScope = "Editor PhysicsScene.Simulate does not deliver collision callbacks. Scraping checks therefore use all eight actual shell BoxCollider corners against the flat floor, plus Physics.ComputePenetration; wheel support uses native WheelCollider.GetGroundHit with exact receiver identity.";
            public float fixedStepSeconds = Dt, targetSpeedMetresPerSecond = SpeedTarget, steeringDegrees = SteeringDegrees;
            public int stepsPerPhase = PhaseSteps, completedSubjects, nativeErrors;
            public bool settingsRestored, fixtureReferencesRestored, disposableObjectsReleased;
            public List<Subject> subjects = new List<Subject>();
            public List<string> errors = new List<string>();
        }
        [Serializable] sealed class Subject
        {
            public string id, result = "RUNNING", sourceBody, sourceWheels, error;
            public bool factoryBuilt, fallbackUsed, fourWheelsSettled, motorDisabled, physicalConfigurationPreserved;
            public float mass, torquePerWheel, finalSpeed;
            public Vector3 shellCenter, shellSize;
            public Phase straight, steer;
            public List<Wheel> wheels = new List<Wheel>();
        }
        [Serializable] sealed class Wheel
        {
            public int index, samples, groundedSamples;
            public string collider, visual;
            public float radius, suspensionDistance, targetPosition, spring, damper;
            public float peakAbsoluteRpm, nativePoseAngularTravelDegrees, maxCenterPoseErrorMetres, maxRotationPoseErrorDegrees;
            public Vector3 visualCenterOffset, finalNativePose;
            public Quaternion visualRotationOffset;
        }
        [Serializable] sealed class Phase
        {
            public string name;
            public int samples, minimumGroundedWheels = 4, shellNearFloorSamples, shellPenetrationSamples;
            public float forwardTravel, planarTravel, signedHeadingChangeDegrees, maximumSpeed;
            public float minimumShellClearanceMetres = float.MaxValue, maximumShellPenetrationMetres, maximumTiltDegrees;
            public Vector3 startPosition, endPosition;
            public List<Sample> observations = new List<Sample>();
        }
        [Serializable] sealed class Sample
        {
            public int step, grounded;
            public float speed, shellClearanceMetres, tiltDegrees, frontSteerDegrees;
            public Vector3 position;
        }
        sealed class Rig
        {
            internal AarisVehicleMotor motor;
            internal Rigidbody body;
            internal BoxCollider shell;
            internal WheelCollider[] wheels;
            internal Transform[] visuals;
            internal Vector3[] offsets;
            internal Quaternion[] rotations, previousNativeRotations;
            internal Vector3 initialShellCenter, initialShellSize, centerOfMass;
            internal float mass, linearDamping, angularDamping;
            internal RigidbodyConstraints constraints;
            internal PhysicsScene physics;
        }
        static object Read(object value, string name) => value.GetType().GetField(name, All).GetValue(value);
        static void Write(object value, string name, object item) => value.GetType().GetField(name, All).SetValue(value, item);
        static object FixtureRead(string name) => Fixture.GetField(name, All).GetValue(null);
        static void FixtureWrite(string name, object value) => Fixture.GetField(name, All).SetValue(null, value);
        static object FixtureCall(string name, params object[] args) => Fixture.GetMethod(name, All).Invoke(null, args);
        static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        static bool Finite(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);
        static bool Finite(Quaternion q) => Finite(q.x) && Finite(q.y) && Finite(q.z) && Finite(q.w) &&
            q.x*q.x + q.y*q.y + q.z*q.z + q.w*q.w > .9f && q.x*q.x + q.y*q.y + q.z*q.z + q.w*q.w < 1.1f;
        static void Log(string message, string stack, LogType type)
        {
            if (type != LogType.Error && type != LogType.Assert && type != LogType.Exception) return;
            report.nativeErrors++;
            if (report.nativeErrors <= 24) report.errors.Add(type + ": " + message + "\n" + stack);
        }
        static void Attempt(Action action, string context)
        { try { action(); } catch (Exception e) { report.errors.Add(context + ": " + e.GetBaseException()); } }
        static void Save() => File.WriteAllText(Path.Combine(directory, "vehicle-rolling-native-evidence.json"), JsonUtility.ToJson(report, true));

        static void CheckCabin(string id)
        {
            int count = 0;
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.name != "Cabin upholstery and dash") continue;
                count++;
                Mesh mesh = filter.sharedMesh;
                int pieces = id == "Utility" ? 9 : 13;
                Need(mesh != null && mesh.vertexCount == pieces * 32 && mesh.subMeshCount == 1 &&
                    mesh.indexFormat == IndexFormat.UInt16 && mesh.GetIndexCount(0) == pieces * 180 &&
                    mesh.GetTopology(0) == MeshTopology.Triangles &&
                    mesh.HasVertexAttribute(VertexAttribute.Normal) && mesh.HasVertexAttribute(VertexAttribute.Color),
                    "Cabin geometry or interior shader inputs changed for " + id);
            }
            Need(count == (id == "GT" ? 0 : 1), "Unexpected generated cabin count for " + id);
        }

        static Rig Build(int index, Subject subject)
        {
            object item = Activator.CreateInstance(Fixture.GetNestedType("Subject", BindingFlags.NonPublic), true);
            Write(item,"id",subject.id); Write(item,"paintVariant",Paints[index]);
            Write(item,"pointId",FixtureCall("PaintPoint",subject.id,Paints[index]));
            // BuildCar measures real native wheel geometry against Fixture.floor.
            Need(ReferenceEquals(FixtureRead("floor"),floor) && floorCollider != null, "Production fixture floor was not bound");
            root = (GameObject)FixtureCall("BuildCar",world,item);
            CheckCabin(subject.id);
            subject.factoryBuilt = (bool)Read(item,"factoryBuilt"); subject.fallbackUsed = (bool)Read(item,"usedFallback");
            subject.fourWheelsSettled = (bool)Read(item,"groundedFourWheels");
            subject.sourceBody = (string)Read(item,"actualBodyAsset"); subject.sourceWheels = (string)Read(item,"actualWheelAsset");
            Need(subject.factoryBuilt && !subject.fallbackUsed && subject.fourWheelsSettled, "Production factory/settled contact failed");
            var motor = root.GetComponent<AarisVehicleMotor>(); var body = root.GetComponent<Rigidbody>();
            var rig = new Rig { motor=motor,body=body,shell=root.GetComponent<BoxCollider>(),
                wheels=(WheelCollider[])Read(motor,"wheels"),visuals=(Transform[])Read(motor,"visualWheels"),
                offsets=(Vector3[])Read(motor,"visualWheelCenterOffsets"),rotations=(Quaternion[])Read(motor,"visualWheelRotationOffsets"),
                previousNativeRotations=new Quaternion[4],physics=root.scene.GetPhysicsScene() };
            Need(body != null && !body.isKinematic && body.useGravity && rig.shell != null && rig.shell.enabled && !rig.shell.isTrigger,
                "Production dynamic body/shell is missing");
            Need(rig.wheels.Length==4 && rig.visuals.Length==4 && rig.offsets.Length==4 && rig.rotations.Length==4,"Unexpected production wheel layout");
            int physicalShells=0;
            foreach (Collider c in root.GetComponentsInChildren<Collider>(true))
                if (c.enabled && c.gameObject.activeInHierarchy && !c.isTrigger && !(c is WheelCollider) && c.attachedRigidbody==body)
                { Need(c==rig.shell,"Unsupported extra active chassis collider; clearance evidence would be incomplete"); physicalShells++; }
            Need(physicalShells==1,"Expected one actual production chassis shell");
            rig.initialShellCenter=rig.shell.center; rig.initialShellSize=rig.shell.size;
            rig.mass=body.mass; rig.centerOfMass=body.centerOfMass; rig.constraints=body.constraints;
            rig.linearDamping=body.linearDamping; rig.angularDamping=body.angularDamping;
            subject.mass=body.mass; subject.shellCenter=rig.shell.center; subject.shellSize=rig.shell.size;
            // The receiver is flat, dry road. Verify the actual PhysX values after settling,
            // before direct torque or steering is applied by this fixture.
            object profile = null;
            foreach (object entry in (Array)Read(world, "vehicleTypes"))
                if ((string)Read(entry, "id") == subject.id) { profile = entry; break; }
            Need(profile != null, "Missing handling profile for " + subject.id);
            float travel = (float)Read(profile, "suspensionTravelScale");
            float rate = (float)Read(profile, "suspensionScale");
            float grip = (float)Read(profile, "tyreGripScale");
            float massFactor = Mathf.Clamp(body.mass / 1500f, .55f, 1.55f);
            float radius=0f;
            for (int i=0;i<4;i++)
            {
                WheelCollider wheel=rig.wheels[i]; Need(wheel!=null && rig.visuals[i]!=null,"Production wheel/visual missing");
                Need(wheel.attachedRigidbody==body && wheel.enabled && Finite(rig.offsets[i]) && Finite(rig.rotations[i]),"Invalid wheel binding");
                JointSpring spring=wheel.suspensionSpring;
                Need(Mathf.Approximately(wheel.suspensionDistance, .24f * travel) &&
                    Mathf.Approximately(spring.spring, 32000f * massFactor * rate / Mathf.Sqrt(travel)) &&
                    Mathf.Approximately(spring.damper, 4200f * massFactor * Mathf.Sqrt(rate / travel)) &&
                    Mathf.Approximately(spring.targetPosition, .5f) &&
                    Mathf.Approximately(wheel.forwardFriction.stiffness, 1.15f * grip) &&
                    Mathf.Approximately(wheel.sidewaysFriction.stiffness, 1.35f * grip),
                    "Unexpected settled wheel profile for " + subject.id + " wheel " + i);
                subject.wheels.Add(new Wheel { index=i,collider=wheel.name,visual=rig.visuals[i].name,radius=wheel.radius,
                    suspensionDistance=wheel.suspensionDistance,targetPosition=spring.targetPosition,spring=spring.spring,damper=spring.damper,
                    visualCenterOffset=rig.offsets[i],visualRotationOffset=rig.rotations[i] });
                wheel.GetWorldPose(out Vector3 pose,out rig.previousNativeRotations[i]);
                Need(Finite(pose) && Finite(rig.previousNativeRotations[i]),"Uninitialized settled wheel pose"); radius+=wheel.radius*.25f;
            }
            subject.torquePerWheel=Mathf.Clamp(body.mass*radius*.85f/4f,65f,160f);
            motor.enabled=false; subject.motorDisabled=!motor.enabled;
            // OnDisable sets the production parking brake; release it afterwards.
            foreach (WheelCollider wheel in rig.wheels) { wheel.brakeTorque=0f; wheel.motorTorque=0f; wheel.steerAngle=0f; }
            body.WakeUp(); Physics.SyncTransforms(); return rig;
        }

        static float ShellClearance(Rig rig)
        {
            // Rigidbody's native pose is authoritative even if interpolation is enabled.
            Matrix4x4 pose=Matrix4x4.TRS(rig.body.position,rig.body.rotation,rig.body.transform.lossyScale);
            float lowest=float.MaxValue; Vector3 half=rig.shell.size*.5f;
            for (int x=-1;x<=1;x+=2) for (int y=-1;y<=1;y+=2) for (int z=-1;z<=1;z+=2)
            {
                Vector3 corner=pose.MultiplyPoint3x4(rig.shell.center+Vector3.Scale(half,new Vector3(x,y,z)));
                Need(Finite(corner),"Non-finite chassis corner"); lowest=Mathf.Min(lowest,corner.y);
            }
            return lowest-floorCollider.bounds.max.y;
        }
        static void Observe(Rig rig, Subject subject, Phase phase, int step)
        {
            Rigidbody body=rig.body;
            Need(Finite(body.position) && Finite(body.rotation) && Finite(body.linearVelocity) && Finite(body.angularVelocity),"Non-finite native rigidbody state");
            float speed=body.linearVelocity.magnitude,tilt=Vector3.Angle(body.rotation*Vector3.up,Vector3.up),clearance=ShellClearance(rig);
            phase.samples++; phase.maximumSpeed=Mathf.Max(phase.maximumSpeed,speed); phase.maximumTiltDegrees=Mathf.Max(phase.maximumTiltDegrees,tilt);
            phase.minimumShellClearanceMetres=Mathf.Min(phase.minimumShellClearanceMetres,clearance);
            if (clearance<.003f) phase.shellNearFloorSamples++;
            bool overlaps=Physics.ComputePenetration(rig.shell,body.position,body.rotation,floorCollider,
                floor.transform.position,floor.transform.rotation,out Vector3 direction,out float depth);
            Need(!overlaps || (Finite(direction) && Finite(depth)),"Invalid native shell/floor penetration result");
            if (overlaps) { phase.shellPenetrationSamples++; phase.maximumShellPenetrationMetres=Mathf.Max(phase.maximumShellPenetrationMetres,depth); }
            int grounded=0;
            for (int i=0;i<4;i++)
            {
                WheelCollider wheel=rig.wheels[i]; Wheel item=subject.wheels[i]; item.samples++;
                wheel.GetWorldPose(out Vector3 position,out Quaternion rotation);
                Need(Finite(position) && Finite(rotation) && Finite(wheel.rpm),"Non-finite rolling wheel pose/rpm");
                item.peakAbsoluteRpm=Mathf.Max(item.peakAbsoluteRpm,Mathf.Abs(wheel.rpm));
                item.nativePoseAngularTravelDegrees+=Quaternion.Angle(rig.previousNativeRotations[i],rotation); rig.previousNativeRotations[i]=rotation;
                Vector3 center=rig.visuals[i].position+rig.visuals[i].rotation*rig.offsets[i];
                float centerError=Vector3.Distance(center,position),rotationError=Quaternion.Angle(rig.visuals[i].rotation,rotation*rig.rotations[i]);
                Need(Finite(center) && Finite(centerError) && Finite(rotationError),"Non-finite visible wheel transform");
                item.maxCenterPoseErrorMetres=Mathf.Max(item.maxCenterPoseErrorMetres,centerError);
                item.maxRotationPoseErrorDegrees=Mathf.Max(item.maxRotationPoseErrorDegrees,rotationError); item.finalNativePose=position;
                Need(centerError<=.002f && rotationError<=.25f,"Production visual wheel failed to follow its native rolling/steering pose");
                if (wheel.GetGroundHit(out WheelHit hit))
                {
                    Need(hit.collider==floorCollider && Finite(hit.point) && Finite(hit.normal) && Finite(hit.force) &&
                        Finite(hit.forwardSlip) && Finite(hit.sidewaysSlip),"Invalid or unexpected native wheel support receiver");
                    item.groundedSamples++; grounded++;
                }
            }
            phase.minimumGroundedWheels=Mathf.Min(phase.minimumGroundedWheels,grounded);
            if (step%50==0 || step==PhaseSteps-1) phase.observations.Add(new Sample { step=step+1,grounded=grounded,speed=speed,
                shellClearanceMetres=clearance,tiltDegrees=tilt,frontSteerDegrees=rig.wheels[0].steerAngle,position=body.position });
            Need(clearance>=.003f && (!overlaps || depth<=.0005f),"Physical chassis touches or penetrates the floor during low-speed rolling");
            Need(tilt<=30f && grounded>=3,"Low-speed flat-floor stability/contact smoke failed");
            Need(speed<=6f && Mathf.Abs(body.position.x)<65f && Mathf.Abs(body.position.z)<65f,"Bounded rolling smoke exceeded its speed/floor envelope");
        }
        static Phase Roll(Rig rig, Subject subject, bool steering)
        {
            var phase=new Phase { name=steering?"front-steer":"straight",startPosition=rig.body.position };
            if (steering) subject.steer=phase; else subject.straight=phase;
            Vector3 forward=Vector3.ProjectOnPlane(rig.body.rotation*Vector3.forward,Vector3.up).normalized;
            for (int step=0;step<PhaseSteps;step++)
            {
                Need(!rig.motor.enabled,"Production motor unexpectedly resumed during direct-torque smoke");
                float speed=Vector3.Dot(rig.body.linearVelocity,rig.body.rotation*Vector3.forward);
                float torque=speed<SpeedTarget?subject.torquePerWheel:0f;
                float angle=steering?Mathf.Min(SteeringDegrees,(step+1)*Dt*SteeringDegrees):0f;
                for (int i=0;i<4;i++) { rig.wheels[i].brakeTorque=0f;rig.wheels[i].motorTorque=torque;rig.wheels[i].steerAngle=i<2?angle:0f; }
                rig.physics.Simulate(Dt);
                typeof(AarisVehicleMotor).GetMethod("SyncVisibleWheels",All).Invoke(rig.motor,null);
                Observe(rig,subject,phase,step);
            }
            phase.endPosition=rig.body.position;
            Vector3 movement=Vector3.ProjectOnPlane(phase.endPosition-phase.startPosition,Vector3.up);
            phase.planarTravel=movement.magnitude;phase.forwardTravel=Vector3.Dot(movement,forward);
            Vector3 after=Vector3.ProjectOnPlane(rig.body.rotation*Vector3.forward,Vector3.up).normalized;
            phase.signedHeadingChangeDegrees=Vector3.SignedAngle(forward,after,Vector3.up);
            Need(phase.forwardTravel>.75f,"Applied wheel torque did not produce actual forward translation");
            if (steering) Need(Mathf.Abs(phase.signedHeadingChangeDegrees)>2f,"Native front steering did not turn the moving chassis");
            return phase;
        }
        static void ValidateEnd(Rig rig, Subject subject)
        {
            subject.finalSpeed=rig.body.linearVelocity.magnitude;
            bool unchanged=rig.body.mass==rig.mass && rig.body.centerOfMass==rig.centerOfMass && rig.body.constraints==rig.constraints &&
                rig.body.linearDamping==rig.linearDamping && rig.body.angularDamping==rig.angularDamping &&
                rig.shell.center==rig.initialShellCenter && rig.shell.size==rig.initialShellSize;
            for (int i=0;i<4;i++)
            {
                WheelCollider wheel=rig.wheels[i];Wheel item=subject.wheels[i];JointSpring spring=wheel.suspensionSpring;
                unchanged &= wheel.radius==item.radius && wheel.suspensionDistance==item.suspensionDistance && spring.targetPosition==item.targetPosition &&
                    spring.spring==item.spring && spring.damper==item.damper;
                Need(item.samples==2*PhaseSteps && item.groundedSamples>=item.samples*.95f,"A wheel lost sustained floor support");
                Need(item.nativePoseAngularTravelDegrees>90f && item.peakAbsoluteRpm>1f,"A wheel never actually rolled");
                Need(wheel.GetGroundHit(out WheelHit hit) && hit.collider==floorCollider,"Final four-wheel native contact is missing");
            }
            subject.physicalConfigurationPreserved=unchanged;Need(unchanged,"The smoke changed the production physical configuration");
        }
        // Steering can change with the calipers hidden. A sleeping car then
        // needs one fresh pose when the player walks back into close range.
        static void CheckParkedCalipers(Rig rig)
        {
            var motor = rig.motor;
            var calipers = (Transform[])Read(motor, "brakeCalipers");
            var tick = (Action)typeof(AarisVehicleMotor).GetMethod("LateUpdate", All)
                .CreateDelegate(typeof(Action), motor);
            var viewer = new GameObject("Rolling QA observer");
            try
            {
                motor.ConfigureMeshLod(viewer.transform);
                void Sample(float distance)
                {
                    viewer.transform.position = motor.transform.position + Vector3.right * distance;
                    Write(motor, "nextLampDetailSampleAt", 0f);
                    tick();
                }
                rig.wheels[0].steerAngle = 19f;
                rig.wheels[1].steerAngle = 14f;
                rig.body.Sleep();
                Sample(5f);
                Need(calipers.Length == 4 && calipers[0].gameObject.activeInHierarchy,
                    "Missing near brake calipers");
                Quaternion initial = calipers[0].rotation;
                for (int i = 0; i < 4; i++)
                {
                    Quaternion carrier = motor.transform.rotation * Quaternion.Euler(0f, rig.wheels[i].steerAngle, 0f);
                    Need(Quaternion.Angle(calipers[i].rotation, carrier * Quaternion.Euler(-35f, 0f, 0f)) < .1f,
                        "Brake carrier did not follow its own steering angle");
                }
                rig.wheels[0].steerAngle = rig.wheels[1].steerAngle = 0f;
                rig.body.Sleep();
                Write(motor, "sleepingWheelPoseCurrent", false);
                Sample(65f);
                Need(!calipers[0].gameObject.activeInHierarchy &&
                    Quaternion.Angle(initial, calipers[0].rotation) < .1f,
                    "Distant brake caliper updated while hidden");
                Need(rig.body.IsSleeping() && (bool)Read(motor, "sleepingWheelPoseCurrent"),
                    "Distant sleep precondition failed");
                Sample(25f);
                Need(!calipers[0].gameObject.activeInHierarchy, "Lost distance hysteresis");
                Sample(5f);
                Quaternion aligned = motor.transform.rotation * Quaternion.Euler(-35f, 0f, 0f);
                foreach (Transform part in calipers)
                    Need(part.gameObject.activeInHierarchy && Quaternion.Angle(part.rotation, aligned) < .1f,
                        "Stale brake pose on return to sleeping vehicle");
                Need(rig.body.IsSleeping(), "Showing the brakes woke the parked car");
            }
            finally { Object.DestroyImmediate(viewer); }
        }

        static void ClearSubject()
        {
            if (root!=null) FixtureCall("DestroySubject",root);root=null;
            if (world!=null)
            {
                var children=new List<GameObject>();foreach (Transform child in world.transform) children.Add(child.gameObject);
                foreach (GameObject child in children) if (child!=null) FixtureCall("DestroySubject",child);
            }
        }
        public static void RunBatch()
        {
            string requested=Environment.GetEnvironmentVariable("AARIS_VEHICLE_ROLLING_QA_DIR");
            Need(!string.IsNullOrWhiteSpace(requested) && Path.GetFullPath(requested).StartsWith("/tmp/",StringComparison.Ordinal),"Set AARIS_VEHICLE_ROLLING_QA_DIR to a private /tmp directory");
            Need(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode && SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Null,"Use a native batch Editor outside Play Mode");
            Need(!running && !(bool)FixtureRead("running"),"Another fleet fixture is active");
            directory=Path.GetFullPath(requested);Directory.CreateDirectory(directory);
            report=new Report { unity=Application.unityVersion,graphicsApi=SystemInfo.graphicsDeviceType.ToString() };
            SimulationMode previous=Physics.simulationMode;running=true;Application.logMessageReceived+=Log;
            try
            {
                Physics.simulationMode=SimulationMode.Script;
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                floor=new GameObject("Rolling QA flat receiver");floorCollider=floor.AddComponent<BoxCollider>();
                floorCollider.center=new Vector3(0f,-.25f,0f);floorCollider.size=new Vector3(160f,.5f,160f);
                oldFloor=FixtureRead("floor");oldEvidence=FixtureRead("evidence");fixtureBound=true;
                factoryEvidence=Activator.CreateInstance(Fixture.GetNestedType("Evidence",BindingFlags.NonPublic),true);
                FixtureWrite("floor",floor);FixtureWrite("evidence",factoryEvidence);Physics.SyncTransforms();
                world=new GameObject("Rolling QA production vehicle factory").AddComponent<AarisVehicleWorld>();world.enabled=false;
                Need((bool)typeof(AarisVehicleWorld).GetMethod("Setup",All,null,Type.EmptyTypes,null).Invoke(world,null),"Production Setup failed");
                for (int index=0;index<Ids.Length;index++)
                {
                    var subject=new Subject { id=Ids[index] };report.subjects.Add(subject);Save();
                    try { Rig rig=Build(index,subject);Roll(rig,subject,false);Roll(rig,subject,true);ValidateEnd(rig,subject);CheckParkedCalipers(rig);subject.result="PASS";report.completedSubjects++; }
                    catch (Exception e) { subject.result="FAIL";subject.error=e.GetBaseException().ToString();report.errors.Add(subject.id+": "+subject.error); }
                    finally { Attempt(ClearSubject,"Subject cleanup");Save(); }
                }
                foreach (object error in (IList)Read(factoryEvidence,"errors")) report.errors.Add("Production factory: "+error);
            }
            catch (Exception e) { report.errors.Add(e.GetBaseException().ToString()); }
            finally
            {
                Attempt(ClearSubject,"Final subject cleanup");
                Attempt(()=>{ if(world!=null) FixtureCall("DisposeFactory",world); },"Factory cleanup");
                Attempt(()=>{ if(floor!=null) Object.DestroyImmediate(floor); },"Floor cleanup");
                Attempt(()=>{ if(fixtureBound){FixtureWrite("floor",oldFloor);FixtureWrite("evidence",oldEvidence);} },"Fixture restore");
                Physics.simulationMode=previous;report.settingsRestored=Physics.simulationMode==previous;
                report.fixtureReferencesRestored=!fixtureBound || (ReferenceEquals(FixtureRead("floor"),oldFloor) && ReferenceEquals(FixtureRead("evidence"),oldEvidence));
                report.disposableObjectsReleased=world==null && root==null && floor==null;
                if (!report.settingsRestored || !report.fixtureReferencesRestored || !report.disposableObjectsReleased) report.errors.Add("Incomplete fixture cleanup/restoration");
                if (report.completedSubjects!=4) report.errors.Add("Rolling coverage did not pass all four production cars");
                report.result=report.errors.Count==0 && report.nativeErrors==0?"PASS":"FAIL";
                int exit=report.result=="PASS"?0:1;
                try { Save(); } catch(Exception e) { exit=1;Debug.LogError("Could not save rolling QA evidence: "+e); }
                Application.logMessageReceived-=Log;running=false;
                Debug.Log("AARIS_VEHICLE_ROLLING_NATIVE_"+report.result+" subjects="+report.completedSubjects+" nativeErrors="+report.nativeErrors);
                EditorApplication.Exit(exit);
            }
        }
    }
}
#endif
