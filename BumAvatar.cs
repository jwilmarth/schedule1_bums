using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppScheduleOne.Avatar;
using Il2CppScheduleOne.AvatarFramework.Animation;
using Il2CppScheduleOne.Core.Avatar;
using Il2CppScheduleOne.Core.Avatar.Properties;
using Il2CppScheduleOne.NPCs;
using UnityEngine;
using UnityEngine.AI;

namespace Bums
{
    /// <summary>
    /// Makes a bum's body: a copy of a townsperson's avatar (with the NPC's AI, networking and interaction scripts
    /// removed before they ever run), dressed in a ragged outfit generated from a seed, plus a navigation agent.
    /// </summary>
    public static class BumAvatar
    {
        static GameObject _holder; // inactive parent: copies are made here so their scripts don't start

        // Scripts kept on the copy: what's needed to show, dress and animate an avatar.
        static readonly HashSet<string> Keep = new()
        {
            "Avatar", "AvatarAppearance", "AttachmentAnchorProviderComponent", "EyeController", "EyebrowController",
            "Eye", "Eyebrow", "AvatarObject", "AvatarAttachment", "SkinnedAvatarAttachment", "HairAvatarObject",
            "FaceAvatarObject", "AttachmentColorApplicator", "AvatarLODBoundsUpdater",
            // Not "AvatarAnimation": it rewrote the animator's walk value to 0 every frame (it expects an NPC
            // to drive it). The mod drives the animator itself.
        };

        public class Body
        {
            public GameObject Root;
            public AvatarAppearance Appearance;
            public AvatarAnimation Animation;
            public Animator Animator;
            public NavMeshAgent Agent;
            public Il2CppScheduleOne.AvatarFramework.Avatar Avatar;
            public float Direction;     // current walk-animation value (smoothed)
            public AnimationCurve DirectionCurve; // speed (0..1 of run speed) -> walk-animation value
            public bool Crouch;         // bending down to pick something up
            public Animator[] AllAnimators = new Animator[0];
            public float DiagnoseAt;    // time for the follow-up animation diagnosis
            public Renderer[] HiddenHair = new Renderer[0]; // hair under a hat, kept hidden every frame
            public Transform Visual;    // the avatar copy under the root
            public float NextGroundCheck;
            public bool HatOn; public float NextHairScan;     // hair can load in after dressing: re-scan now and then
        }

        /// <summary>Pick a townsperson to base a new bum on (any NPC with an avatar).</summary>
        // FindObjectsOfType costs ~50 ms in this game, so the townsperson list is cached for a few minutes.
        static List<NPC> _npcCache;
        static float _npcCacheAt = -999f;

        public static void ClearCache() => _npcCache = null;
        public static List<NPC> CachedNpcs => _npcCache;

        public static NPC PickSource(System.Random rng, string preferredId = null)
        {
            if (_npcCache == null || Time.unscaledTime - _npcCacheAt > 300f)
            {
                _npcCache = UnityEngine.Object.FindObjectsOfType<NPC>(true)
                    .Where(n => n != null && n.Avatar != null && n.Avatar.Appearance != null && Id(n) != null).ToList();
                _npcCacheAt = Time.unscaledTime;
            }
            var npcs = _npcCache.Where(n => n != null && n.Avatar != null).ToList();
            if (npcs.Count == 0) return null;
            if (preferredId != null)
            {
                var match = npcs.FirstOrDefault(n => Id(n) == preferredId);
                if (match != null) return match;
            }
            return npcs[rng.Next(npcs.Count)];
        }

        public static string Id(NPC n)
        {
            try { return n.HasNPCData ? n.ID : null; } catch { return null; }
        }

        public static Body Create(NPC source, int seed, Vector3 position)
        {
            if (_holder == null)
            {
                _holder = new GameObject("Bums_Holder");
                _holder.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(_holder);
            }

            // The speed-to-animation curve lives on the game's AvatarAnimation, which is removed from the copy: take it
            // from the original townsperson.
            AnimationCurve dirCurve = null;
            try { dirCurve = source.Avatar.GetComponentInChildren<AvatarAnimation>(true)?.DirectionAnimationValueCurve; } catch { }
            var copy = UnityEngine.Object.Instantiate(source.Avatar.gameObject, _holder.transform);
            copy.name = "Bum_" + seed;
            foreach (var imp in copy.GetComponentsInChildren<Il2CppScheduleOne.Avatar.Impostors.AvatarImpostor>(true))
                if (imp != null && imp.gameObject != copy) imp.gameObject.SetActive(false);
            foreach (var mb in copy.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null || Keep.Contains(mb.GetIl2CppType().Name)) continue;
                try { UnityEngine.Object.DestroyImmediate(mb); } catch { }
            }
            foreach (var c in copy.GetComponentsInChildren<Collider>(true)) if (c != null) c.enabled = false;
            foreach (var rb in copy.GetComponentsInChildren<Rigidbody>(true)) if (rb != null) { rb.isKinematic = true; rb.detectCollisions = false; }
            foreach (var a in copy.GetComponentsInChildren<AudioSource>(true)) if (a != null) a.enabled = false;
            foreach (var ps in copy.GetComponentsInChildren<ParticleSystemRenderer>(true)) if (ps != null) ps.enabled = false;
            foreach (var cv in copy.GetComponentsInChildren<Canvas>(true)) if (cv != null) cv.gameObject.SetActive(false);
            foreach (var mr in copy.GetComponentsInChildren<MeshRenderer>(true))
                if (mr != null && (mr.gameObject.name == "Capsule" || mr.gameObject.name == "Sphere")) mr.enabled = false;

            // Put it in the world the way real NPCs are built: a root at the feet (which the navigation agent moves and
            // turns), with the avatar under it at exactly the offset and rotation it has inside its NPC. Setting the
            // avatar's own rotation directly threw away its built-in tilt and left it lying face down in the air.
            var npcRoot = source.transform;
            var avatarT = source.Avatar.transform;
            var localPos = Quaternion.Inverse(npcRoot.rotation) * (avatarT.position - npcRoot.position);
            var localRot = Quaternion.Inverse(npcRoot.rotation) * avatarT.rotation;
            var localScale = avatarT.localScale;
            // A standing townsperson's avatar sits right at their feet. One who is sitting (bench, car seat) has it
            // shifted (seen: 0.9 m aside, 0.37 m down), and copying that put a bum knee deep in the ground. Bums stand.
            if (localPos.sqrMagnitude > 0.0001f) Mod.Log.Msg($"Source NPC's avatar was offset {localPos} (sitting?); standing the bum up");
            localPos = Vector3.zero;
            if (Quaternion.Angle(localRot, Quaternion.identity) > 5f) localRot = Quaternion.identity;

            var root = new GameObject("Bum_" + seed);
            UnityEngine.Object.DontDestroyOnLoad(root);
            root.transform.position = position;
            root.transform.rotation = Quaternion.Euler(0, (seed % 360), 0);

            copy.transform.SetParent(root.transform, false);
            copy.transform.localPosition = localPos;
            copy.transform.localRotation = localRot;
            copy.transform.localScale = localScale;
            copy.SetActive(true);

            var body = new Body
            {
                Root = root,
                Visual = copy.transform,
                Appearance = copy.GetComponentInChildren<AvatarAppearance>(true),
                Animation = copy.GetComponentInChildren<AvatarAnimation>(true),
                Animator = copy.GetComponentInChildren<Animator>(true),
            };
            body.Avatar = copy.GetComponentInChildren<Il2CppScheduleOne.AvatarFramework.Avatar>(true);
            body.DirectionCurve = dirCurve;
            try
            {
                if (body.Avatar != null)
                {
                    // The avatar manages its own animation by distance (Avatar.UpdateAnimationActive). On a copy that
                    // goes wrong (it tries to switch to the removed far-away impostor, errors, and leaves the animator
                    // off), so make it think it's always close enough.
                    body.Avatar._cullingRange = 1e7f;
                    body.Avatar.SetVisible(true);
                }
            }
            catch { }

            // The townsperson we copied may have had their animation paused (indoors / far away); the copy inherits
            // that and holds a frozen pose. Switch it back on.
            try
            {
                if (body.Animator != null) { body.Animator.enabled = true; body.Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate; }
                body.Animation?.SetAnimationEnabled(true);
                body.Animation?.SetGrounded(true);
            }
            catch (Exception e) { Mod.Log.Warning($"Could not switch bum animation on: {e.Message}"); }
            Mod.Log.Msg($"Bum avatar offset inside its NPC: pos {localPos}, rot {localRot.eulerAngles}");
            body.AllAnimators = copy.GetComponentsInChildren<Animator>(true).ToArray();
            Diagnose(body, copy, "at spawn");
            body.DiagnoseAt = Time.unscaledTime + 3f;

            // Everything the townsperson had attached (hair, hats, belts, vests...) is replaced by the bum's own look.
            // The game strips its AvatarObject tags from attached pieces, so those can't be relied on to find them:
            // note what's attached before dressing and remove exactly that afterwards.
            var copied = Attached(copy);
            Dress(body, source, seed);
            int gone = 0;
            foreach (var go in copied) if (go != null && !IsFacialHair(go.name)) { UnityEngine.Object.DestroyImmediate(go); gone++; }
            Mod.Log.Msg($"Bum: removed {gone} piece(s) the townsperson had on");
            try { body.Animator?.Rebind(); } catch { } // hierarchy changed (copied clothes removed, new ones added)
            AddAgent(body, source, position);
            return body;
        }

        // ---------------------------------------------------------------- look

        static readonly string[] Tops = { "stainedsinglet", "stainedsinglet", "flannelbuttonupshirt", "tshirt", "buttonupshirtrolled" };
        static readonly string[] Bottoms = { "cargopants", "cargopants", "jeans" };
        static readonly string[] Shoes = { "combatboots", "sneakers", "sneakers" };
        static readonly Color[] Dirty =
        {
            new Color32(0x5B, 0x52, 0x40, 255), new Color32(0x6E, 0x6A, 0x5E, 255), new Color32(0x4A, 0x5A, 0x3A, 255),
            new Color32(0x7A, 0x5C, 0x3E, 255), new Color32(0x8A, 0x85, 0x78, 255), new Color32(0x3E, 0x3A, 0x34, 255),
            new Color32(0x6B, 0x4E, 0x3A, 255), new Color32(0x55, 0x5E, 0x63, 255),
        };

        static readonly Color[] WeatheredHair =
        {
            new Color32(0x8E, 0x8A, 0x84, 255), new Color32(0xB5, 0xB0, 0xA6, 255), new Color32(0x5E, 0x5A, 0x55, 255), // greys
            new Color32(0x4A, 0x38, 0x2A, 255), new Color32(0x3A, 0x2E, 0x26, 255),                                    // dirty browns
            new Color32(0x2A, 0x26, 0x24, 255),                                                                         // faded black
            new Color32(0x9C, 0x86, 0x5C, 255), new Color32(0x7E, 0x5E, 0x3E, 255),                                    // dirty blond / ginger
        };

        static List<string> _faces, _hairs;

        /// <summary>Replace the townsperson's face and hairstyle with random ones from the game's options.</summary>
        static void SwapFaceAndHair(NakedAppearance naked, System.Random rng)
        {
            try
            {
                if (_faces == null)
                {
                    _faces = new List<string>(); _hairs = new List<string>();
                    var all = AvatarObjectLibrary.GetAllAvatarObjects();
                    if (all == null || all.Count == 0) { AvatarObjectLibrary.Initialize(); all = AvatarObjectLibrary.GetAllAvatarObjects(); }
                    for (int i = 0; all != null && i < all.Count; i++)
                    {
                        var o = all[i];
                        if (o == null || string.IsNullOrEmpty(o.Id)) continue;
                        if (o.TryCast<FaceAvatarObject>() != null) _faces.Add(o.Id);
                        else if (o.TryCast<HairAvatarObject>() != null) _hairs.Add(o.Id);
                    }
                }
                var keep = new List<SerializedAvatarObject>();
                var objs = naked.AvatarObjects;
                for (int i = 0; objs != null && i < objs.Length; i++)
                {
                    var o = objs[i];
                    if (o == null || o.IsNull() || _faces.Contains(o.Id) || _hairs.Contains(o.Id)) continue;
                    keep.Add(o);
                }
                var none = new Il2CppReferenceArray<SerializedColorProperty>(0);
                if (_faces.Count > 0) keep.Add(new SerializedAvatarObject(_faces[rng.Next(_faces.Count)], none));
                if (_hairs.Count > 0 && rng.NextDouble() > 0.15) keep.Add(new SerializedAvatarObject(_hairs[rng.Next(_hairs.Count)], none)); // 15%: no hair
                naked.AvatarObjects = new Il2CppReferenceArray<SerializedAvatarObject>(keep.ToArray());
            }
            catch (Exception e) { Mod.Log.Warning($"Could not change a bum's face/hair: {e.Message}"); }
        }

        /// <summary>
        /// The copy arrives wearing its townsperson's clothes and holding their things (a priest's robe, an umbrella,
        /// brass knuckles...). ApplyOutfit only adds on top, because the copy doesn't know which pieces it has on, so
        /// remove all worn clothing and anything held in the hands first. Hair and face (natural objects) stay.
        /// </summary>
        static void StripCopiedGear(Body body)
        {
            int clothes = 0, held = 0;
            try
            {
                foreach (var o in body.Root.GetComponentsInChildren<AvatarObject>(true))
                {
                    if (o == null) continue;
                    if (o.PrimaryType == AvatarObject.EType.Worn) { UnityEngine.Object.DestroyImmediate(o.gameObject); clothes++; }
                }
                if (body.Avatar != null)
                {
                    // The hand containers ARE the hand bones: their children include the finger bones, which must stay
                    // (deleting them stretched the hands to a far-off point). Only remove props: children that show a
                    // mesh and aren't part of the skeleton (umbrella, brass knuckles, phone...).
                    foreach (var hand in new[] { body.Avatar._rightHandContainer, body.Avatar._leftHandContainer })
                    {
                        if (hand == null) continue;
                        for (int i = hand.childCount - 1; i >= 0; i--)
                        {
                            var child = hand.GetChild(i);
                            if (child.name.StartsWith("mixamorig")) continue;
                            if (child.GetComponentsInChildren<Renderer>(true).Length == 0) continue;
                            UnityEngine.Object.DestroyImmediate(child.gameObject); held++;
                        }
                    }
                }
                foreach (var eq in body.Root.GetComponentsInChildren<Il2CppScheduleOne.AvatarFramework.Equipping.AvatarEquippable>(true))
                    if (eq != null) { UnityEngine.Object.DestroyImmediate(eq.gameObject); held++; }
            }
            catch (Exception e) { Mod.Log.Warning($"Could not strip a bum's copied clothes: {e.Message}"); }
            if (Mod.Settings != null) Mod.Log.Msg($"Bum: removed {clothes} copied clothing piece(s) and {held} held item(s)");
        }

        static void Dress(Body body, NPC source, int seed)
        {
            if (body.Appearance == null) return;
            var rng = new System.Random(seed);
            StripCopiedGear(body);
            try
            {
                // Body: based on the townsperson, but drifted far enough that they aren't recognisable: a different
                // face and hairstyle, weathered hair and skin, and a new build. All from the seed, so a bum looks the
                // same every time they appear.
                var src = source.Avatar.Appearance.AppliedNakedAppearance;
                if (src != null)
                {
                    var naked = src.Clone();
                    float R() => (float)rng.NextDouble();
                    naked.Weight = Mathf.Clamp01(0.05f + R() * R() * 0.6f);            // mostly thin
                    naked.Height = Mathf.Clamp(naked.Height + (R() - 0.5f) * 0.14f, 1.6f, 1.9f);
                    naked.HairColor = WeatheredHair[rng.Next(WeatheredHair.Length)];
                    var skin = naked.SkinColor;                                        // a touch darker and duller
                    float grey = (skin.r + skin.g + skin.b) / 3f;
                    naked.SkinColor = Color.Lerp(skin, new Color(grey, grey, grey), 0.15f) * (0.88f + R() * 0.08f);
                    naked.SkinColor = new Color(naked.SkinColor.r, naked.SkinColor.g, naked.SkinColor.b, 1f);
                    SwapFaceAndHair(naked, rng);
                    // The copy's own hair and face objects came along with Instantiate, but the copy's appearance
                    // doesn't know about them (that list isn't serialized), so applying the new look adds a second
                    // hairstyle beside the old one: uncoloured, and not hidden by hats. Remove the old ones after.
                    var old = new List<GameObject>();
                    foreach (var o in body.Root.GetComponentsInChildren<AvatarObject>(true))
                        if (o != null && (o.TryCast<HairAvatarObject>() != null || o.TryCast<FaceAvatarObject>() != null)) old.Add(o.gameObject);
                    body.Appearance.ApplyNakedAppearance(naked);
                    int removed = 0;
                    foreach (var go in old) if (go != null) { UnityEngine.Object.DestroyImmediate(go); removed++; }
                    if (removed > 0) Mod.Log.Msg($"Bum: removed {removed} copied hair/face object(s)");
                }
            }
            catch (Exception e) { Mod.Log.Warning($"Bum body look failed: {e.Message}"); }

            try
            {
                Color C() => Dirty[rng.Next(Dirty.Length)];
                var items = new List<(string id, Color c)>
                {
                    (Tops[rng.Next(Tops.Length)], C()),
                    (Bottoms[rng.Next(Bottoms.Length)], C()),
                    (Shoes[rng.Next(Shoes.Length)], C()),
                };
                if (rng.NextDouble() < 0.6) items.Add(("fingerlessgloves", C()));
                double hat = rng.NextDouble();
                bool wearingHat = hat < 0.65;
                if (hat < 0.5) items.Add(("beanie", C())); else if (wearingHat) items.Add(("cap", C()));

                var list = new Il2CppSystem.Collections.Generic.List<SerializedAvatarObject>();
                foreach (var (id, c) in items)
                {
                    var colors = new Il2CppReferenceArray<SerializedColorProperty>(new[] { new SerializedColorProperty("MainColor", c) });
                    list.Add(new SerializedAvatarObject(id, colors));
                }
                body.Appearance.ApplyOutfit(list);
                // Hair under a hat: the hairstyle was swapped after the copy's own hair/hat state was set, and some
                // hats don't hide hair, so long styles poked through. Hide hair under a bum's hat; otherwise let the
                // game re-check which worn items hide hair.
                if (wearingHat) body.Appearance.SetHairVisible(false);
                else body.Appearance.RefreshHairBlocked();
                // SetHairVisible alone didn't stick (the avatar re-shows renderers when its visibility updates), so
                // keep the hair's renderers switched off from Animate every frame.
                body.HatOn = wearingHat;
                if (wearingHat) ScanHair(body, true);
            }
            catch (Exception e) { Mod.Log.Warning($"Bum outfit failed: {e.Message}"); }
        }

        // ---------------------------------------------------------------- walking

        static void AddAgent(Body body, NPC source, Vector3 position)
        {
            try
            {
                var agent = body.Root.AddComponent<NavMeshAgent>();
                var template = source.GetComponentInChildren<NavMeshAgent>(true);
                if (template != null)
                {
                    agent.agentTypeID = template.agentTypeID;
                    agent.radius = template.radius;
                    agent.height = template.height;
                    agent.baseOffset = template.baseOffset;
                    agent.areaMask = template.areaMask;
                }
                agent.speed = Mathf.Clamp(Mod.Settings.WanderSpeed, 0.2f, 3f); // set per state each frame by BumManager
                agent.angularSpeed = 220f;
                agent.acceleration = 5f;
                agent.stoppingDistance = 0.8f;
                agent.autoBraking = true;
                // Manholes are off-mesh links down into the sewer; NPCs take them on purpose, bums never should.
                agent.autoTraverseOffMeshLink = false;
                if (NavMesh.SamplePosition(position, out var hit, 10f, NavMesh.AllAreas)) agent.Warp(hit.position);
                body.Agent = agent;
            }
            catch (Exception e) { Mod.Log.Warning($"Bum navigation failed: {e.Message}"); }
        }

        /// <summary>A random reachable point within `radius` of `around` (or null).</summary>
        /// <summary>
        /// A complete walking route that doesn't use a ladder or manhole. Those are off-mesh links, which bums don't
        /// take; a route through one left them standing at the link forever. On the route they show up as a sharp
        /// height jump between two corners close together.
        /// </summary>
        public static bool WalkableTo(NavMeshAgent agent, Vector3 to, NavMeshPath path)
        {
            if (agent == null || !agent.isOnNavMesh || !agent.CalculatePath(to, path) || path.status != NavMeshPathStatus.PathComplete) return false;
            var c = path.corners;
            for (int i = 1; i < c.Length; i++)
            {
                var d = c[i] - c[i - 1];
                // near-vertical climbs only (ladders, manholes); stairs and ramps are far shallower
                if (Mathf.Abs(d.y) > 1.2f && new Vector2(d.x, d.z).magnitude < 0.6f * Mathf.Abs(d.y)) return false;
            }
            return true;
        }

        static readonly NavMeshPath _goPath = new();
        /// <summary>Walk there if it can be reached without ladders or manholes.</summary>
        public static bool Go(NavMeshAgent agent, Vector3 to)
        {
            try { return WalkableTo(agent, to, _goPath) && agent.SetPath(_goPath); }
            catch { return false; }
        }

        /// <summary>
        /// On a roof or other raised spot (reached by a ladder, which the walkable map treats as a link)? True when
        /// most of the walkable ground around it is a storey or more below.
        /// </summary>
        public static bool IsUpHigh(Vector3 p)
        {
            int below = 0;
            for (int k = 0; k < 8; k++)
            {
                float ang = k * Mathf.PI / 4f;
                var q = p + new Vector3(Mathf.Cos(ang) * 8f, -4.5f, Mathf.Sin(ang) * 8f);
                if (NavMesh.SamplePosition(q, out var hit, 2f, NavMesh.AllAreas) && hit.position.y < p.y - 3f) below++;
            }
            return below >= 5;
        }

        public static Vector3? RandomPoint(Vector3 around, float minRadius, float radius)
        {
            for (int i = 0; i < 8; i++)
            {
                var dir = UnityEngine.Random.insideUnitCircle.normalized * UnityEngine.Random.Range(minRadius, radius);
                var p = around + new Vector3(dir.x, 0, dir.y);
                // (not a spot far below: under the street is the sewer)
                if (NavMesh.SamplePosition(p, out var hit, 6f, NavMesh.AllAreas) && hit.position.y > p.y - 2.5f && !IsUpHigh(hit.position)) return hit.position;
            }
            return null;
        }

        /// <summary>Log the state of the bum's animators and skeleton (to work out why it might not animate).</summary>
        static void Diagnose(Body body, GameObject copy, string when)
        {
            try
            {
                var sb = new System.Text.StringBuilder($"Bum animation check ({when}): ");
                foreach (var an in body.AllAnimators)
                {
                    if (an == null) continue;
                    var st = an.GetCurrentAnimatorStateInfo(0);
                    sb.Append($"[animator on '{an.gameObject.name}' enabled={an.enabled} active={an.isActiveAndEnabled} speed={an.speed} " +
                              $"controller={(an.runtimeAnimatorController != null ? an.runtimeAnimatorController.name : "none")} " +
                              $"avatar={(an.avatar != null ? an.avatar.name : "none")} culling={an.cullingMode} " +
                              $"state={st.shortNameHash} time={st.normalizedTime:0.000} driven={(an == body.Animator ? "yes" : "no")} " +
                              $"Direction(actual)={SafeFloat(an, "Direction"):0.000}] ");
                }
                int own = 0, foreign = 0;
                foreach (var r in copy.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    var bones = r.bones;
                    if (bones == null || bones.Length == 0 || bones[0] == null) continue;
                    if (bones[0].IsChildOf(copy.transform)) own++; else foreign++;
                }
                sb.Append($"skinned meshes using the bum's own bones: {own}, using bones elsewhere: {foreign}");
                Mod.Log.Msg(sb.ToString());
            }
            catch (Exception e) { Mod.Log.Warning($"Bum animation check failed: {e.Message}"); }
        }

        /// <summary>Log every visible piece on a bum (to find stray hair) and the animator's parameters (once).</summary>
        static bool _paramsLogged;
        public static void DumpLook(Body body)
        {
            try
            {
                var sb = new System.Text.StringBuilder("Bum look: ");
                foreach (var r in body.Root.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null) continue;
                    string mesh = r.TryCast<SkinnedMeshRenderer>()?.sharedMesh?.name ?? r.GetComponent<MeshFilter>()?.sharedMesh?.name ?? "-";
                    if (mesh.StartsWith("Body_")) continue;
                    AvatarObject ao = null;
                    for (var c = r.transform; c != null && ao == null; c = c.parent) ao = c.GetComponent<AvatarObject>();
                    string kind = ao == null ? "no AvatarObject" : $"{ao.GetIl2CppType().Name} '{ao.Id}' {ao.PrimaryType}";
                    string mat = r.sharedMaterial != null ? r.sharedMaterial.name : "-";
                    sb.Append($"\n   {Path(r.transform, body.Root.transform)} mesh={mesh} mat={mat} on={r.enabled && r.gameObject.activeInHierarchy} ({kind})");
                }
                Mod.Log.Msg(sb.ToString());
                if (!_paramsLogged && body.Animator != null)
                {
                    _paramsLogged = true;
                    var ps = new System.Text.StringBuilder("Bum animator parameters: ");
                    foreach (var p in body.Animator.parameters) ps.Append($"{p.name}({p.type}) ");
                    ps.Append("| layers: ");
                    for (int l = 0; l < body.Animator.layerCount; l++) ps.Append($"{body.Animator.GetLayerName(l)}({body.Animator.GetLayerWeight(l):0.##}) ");
                    Mod.Log.Msg(ps.ToString());
                }
            }
            catch (Exception e) { Mod.Log.Warning($"Bum look dump failed: {e.Message}"); }
        }

        static string Path(Transform t, Transform root)
        {
            var parts = new List<string>();
            for (var c = t; c != null && c != root && parts.Count < 4; c = c.parent) parts.Insert(0, c.name);
            return string.Join("/", parts);
        }

        static float SafeFloat(Animator an, string p) { try { return an.GetFloat(p); } catch { return float.NaN; } }

        static bool _loggedAnim;

        /// <summary>Drive the walk animation from the agent's speed.</summary>
        /// <summary>Pieces attached to the avatar: the children of its "...Attachment" containers.</summary>
        static List<GameObject> Attached(GameObject avatar)
        {
            var list = new List<GameObject>();
            foreach (var t in avatar.GetComponentsInChildren<Transform>(true))
            {
                if (t == null || !t.name.Contains("Attachment") || t.name.StartsWith("mixamorig")) continue;
                for (int i = 0; i < t.childCount; i++) list.Add(t.GetChild(i).gameObject);
            }
            return list;
        }

        static bool IsFacialHair(string n) => n.Contains("Beard") || n.Contains("Moustache") || n.Contains("Mustache") || n.Contains("Goatee") || n.Contains("Stubble");

        // Never on a bum, however they got it.
        static readonly string[] Banned = { "police", "vest", "tactical", "badge", "holster" };
        static bool IsBanned(string n) { n = n.ToLowerInvariant(); foreach (var b in Banned) if (n.Contains(b)) return true; return false; }

        /// <summary>Remove banned gear (police belt, vests...) wherever it shows up. Runs with the hair scan.</summary>
        static void RemoveBanned(Body body)
        {
            foreach (var go in Attached(body.Visual != null ? body.Visual.gameObject : body.Root))
                if (go != null && IsBanned(go.name)) { Mod.Log.Msg($"Bum: removed banned '{go.name}'"); UnityEngine.Object.DestroyImmediate(go); }
        }

        static void ScanHair(Body body, bool log)
        {
            var hidden = new List<Renderer>();
            // Hair pieces lose their HairAvatarObject tag once attached; their material gives them away ("... hair").
            foreach (var r in body.Root.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || r.sharedMaterial == null) continue;
                if (!r.sharedMaterial.name.ToLowerInvariant().Contains("hair")) continue;
                bool facial = false;
                for (var c = r.transform; c != null && !facial; c = c.parent) facial = IsFacialHair(c.name);
                if (!facial) hidden.Add(r);
            }
            if (log || hidden.Count != body.HiddenHair.Length) Mod.Log.Msg($"Bum: hat on, hiding {hidden.Count} hair renderer(s)");
            body.HiddenHair = hidden.ToArray();
        }

        /// <summary>
        /// The walkable surface the agent follows can sit a little under the visible ground (slopes, kerbs); lift the
        /// avatar onto the real ground so feet don't sink in. Checked twice a second.
        /// </summary>
        static void KeepOnGround(Body body)
        {
            if (body.Visual == null || Time.unscaledTime < body.NextGroundCheck) return;
            body.NextGroundCheck = Time.unscaledTime + 0.5f;
            var root = body.Root.transform.position;
            float best = float.NegativeInfinity;
            foreach (var hit in Physics.RaycastAll(root + Vector3.up * 1f, Vector3.down, 2f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.collider == null || hit.collider.attachedRigidbody != null) continue; // people, cars, props
                if (hit.point.y > best) best = hit.point.y;
            }
            float lift = float.IsNegativeInfinity(best) ? 0f : Mathf.Clamp(best - root.y, 0f, 0.5f);
            var lp = body.Visual.localPosition;
            if (Mathf.Abs(lp.y - lift) > 0.01f) body.Visual.localPosition = new Vector3(lp.x, Mathf.Lerp(lp.y, lift, 0.5f), lp.z);
        }

        public static void Animate(Body body)
        {
            try { KeepOnGround(body); } catch { }
            if (Time.unscaledTime >= body.NextHairScan)
            {
                body.NextHairScan = Time.unscaledTime + 1f;
                try { RemoveBanned(body); } catch { }
                if (body.HatOn) try { ScanHair(body, false); } catch { }
            }
            try { foreach (var r in body.HiddenHair) if (r != null && r.enabled) r.enabled = false; } catch { }
            try
            {
                float speed = body.Agent != null ? body.Agent.velocity.magnitude : 0f;
                if (body.Animator == null) return;
                // Keep animation on: game code on the avatar can switch the animator off (see Create).
                // Keep every animator on the bum running at normal speed: the copied townsperson may have had
                // animation paused (switched off or speed 0), and game code can switch it off again.
                foreach (var an in body.AllAnimators)
                {
                    if (an == null) continue;
                    if (!an.enabled) an.enabled = true;
                    if (an.speed <= 0f) an.speed = 1f; // paused by the copied NPC's state
                }
                if (!body.Animator.enabled) body.Animator.enabled = true;
                body.Animator.SetBool("isCrouched", body.Crouch);

                // AvatarAnimation.SetDirection only sets a target that the NPC's own update loop normally applies, and
                // the copy has no NPC, so drive the animator directly: speed -> the game's speed-to-animation curve
                // (scaled by MaxDirectionSpeed = run speed), smoothed so starting/stopping isn't abrupt.
                float target, playback = 1f;
                if (WalkCalibration.Known && speed > 0.15f)
                {
                    // Use the value real NPCs use when walking, and slow the animation to the bum's slower pace so
                    // the legs keep step with the ground (a tiny value would blend mostly into standing still).
                    target = WalkCalibration.Direction;
                    playback = Mathf.Clamp(speed / WalkCalibration.Speed, 0.35f, 1.5f);
                }
                else
                {
                    float norm = Mathf.Clamp01(speed / Mathf.Max(0.1f, AvatarAnimation.MaxDirectionSpeed));
                    target = norm;
                    try
                    {
                        var curve = body.DirectionCurve;
                        if (curve != null && curve.length > 0) target = curve.Evaluate(norm);
                    }
                    catch { }
                }
                body.Direction = Mathf.MoveTowards(body.Direction, target, Time.deltaTime * 2f);
                body.Animator.speed = playback;
                body.Animator.SetFloat("Direction", body.Direction);
                if (body.DiagnoseAt > 0 && Time.unscaledTime >= body.DiagnoseAt)
                {
                    body.DiagnoseAt = 0;
                    Diagnose(body, body.Root, $"3 s later, moving at {speed:0.00} m/s, mod set Direction {body.Direction:0.000}");
                    DumpLook(body);
                }
                body.Animator.SetFloat("Strafe", 0f);
                body.Animator.SetBool("isGrounded", true);

                if (!_loggedAnim && speed > 0.3f)
                {
                    _loggedAnim = true;
                    Mod.Log.Msg($"Bum walking: speed {speed:0.00} m/s -> Direction {target:0.000} (MaxDirectionSpeed {AvatarAnimation.MaxDirectionSpeed})");
                }
            }
            catch { }
        }
    }
    /// <summary>
    /// What a walk looks like for real NPCs: measured from townspeople walking near the player (their navigation
    /// speed and the animator's Direction value at that moment), so bums can use the same value.
    /// </summary>
    public static class WalkCalibration
    {
        public static bool Known => Speed > 0.1f;
        public static float Speed, Direction;
        static readonly List<(float speed, float dir)> Samples = new();
        static float _next;
        static bool _logged;

        public static void Update(Vector3 player, List<NPC> npcs)
        {
            if (Time.unscaledTime < _next || npcs == null) return;
            _next = Time.unscaledTime + 3f;
            try
            {
                foreach (var n in npcs)
                {
                    if (n == null || n.Avatar == null) continue;
                    if ((n.transform.position - player).sqrMagnitude > 60f * 60f) continue;
                    var agent = n.GetComponentInChildren<NavMeshAgent>();
                    if (agent == null || !agent.enabled) continue;
                    float v = agent.velocity.magnitude;
                    if (v < 0.8f || v > 3f) continue; // walking, not standing or running
                    var an = n.Avatar.GetComponentInChildren<Animator>();
                    if (an == null || !an.isActiveAndEnabled) continue;
                    float d = an.GetFloat("Direction");
                    if (d <= 0.05f) continue;
                    Samples.Add((v, d));
                    if (Samples.Count > 40) Samples.RemoveAt(0);
                }
                if (Samples.Count >= 3)
                {
                    var bySpeed = Samples.OrderBy(x => x.speed).ToList();
                    var mid = bySpeed[bySpeed.Count / 2];
                    Speed = mid.speed; Direction = mid.dir;
                    if (!_logged) { _logged = true; Mod.Log.Msg($"Measured a real NPC walk: {Speed:0.00} m/s with Direction {Direction:0.000}"); }
                }
            }
            catch { }
        }
    }
}
