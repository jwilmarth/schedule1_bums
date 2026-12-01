using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppScheduleOne.DevUtilities;
using UnityEngine;

namespace Bums
{
    /// <summary>
    /// Turf: only one bum works each part of town. If two hired bums share a region they fight until one is left
    /// conscious; the loser is knocked out and quits (their unpaid share is paid out first). Near you the fight
    /// plays out (they meet, scuffle, one drops); away from you it's settled at once and you get a notification.
    /// </summary>
    public static class Fights
    {
        class Fight
        {
            public BumActor A, B;
            public float StartedAt, BrawlUntil = -1f, NextBob;
        }

        static Fight _fight; // one at a time; the rest wait their turn
        static float _nextCheck;
        static readonly System.Random Rng = new();

        const float MeetTimeout = 30f, BrawlSeconds = 6f, KnockedOutSeconds = 25f;

        public static bool IsFighting(BumActor a) => _fight != null && (_fight.A == a || _fight.B == a);

        public static void Reset() { _fight = null; _cooldown.Clear(); }

        /// <summary>Another hired bum already works this region (for the talk window's warning).</summary>
        public static HiredBum Rival(string region, HiredBum except) =>
            region == null || Store.Data == null ? null : Store.Data.Hired.FirstOrDefault(h => h != except && h.Region == region);

        public static void Update(Vector3 player, float now)
        {
            if (Store.Data == null) return;
            if (_fight != null) { RunFight(now); return; }
            if (now < _nextCheck) return;
            _nextCheck = now + CheckSeconds;

            // Bums sharing a part of town only fight when they run into each other. Near you: when one comes within
            // NoticeDistance of the other. Away from you: now and then they cross paths (OffscreenFightChance per minute).
            var st = Mod.Settings;
            foreach (var group in Store.Data.Hired.Where(h => h.Region != null).GroupBy(h => h.Region))
            {
                var list = group.ToList(); // in hiring order: earlier = incumbent
                for (int i = 0; i < list.Count; i++)
                    for (int j = i + 1; j < list.Count; j++)
                    {
                        HiredBum a = list[i], b = list[j];
                        if (a.IsOutCold() || b.IsOutCold()) continue;
                        if (_cooldown.TryGetValue((a, b), out var until) && now < until) continue;
                        var actA = BumManager.Actors.FirstOrDefault(x => x.Hired == a && x.Alive);
                        var actB = BumManager.Actors.FirstOrDefault(x => x.Hired == b && x.Alive);
                        if (actA != null && actB != null)
                        {
                            if (Vector3.Distance(actA.Position, actB.Position) > st.NoticeDistance) continue;
                            if (actA.Talking || actB.Talking || actA.SendAwayAfterTalk || actB.SendAwayAfterTalk) continue; // after the chat
                            if (!BumAvatar.WalkableTo(actA.Body.Agent, actB.Position, _path))
                            {
                                _cooldown[(a, b)] = now + 60f; // e.g. one up a ladder: they can see each other but not get there
                                continue;
                            }
                            _fight = new Fight { A = actA, B = actB, StartedAt = now };
                            foreach (var x in new[] { actA, actB }) { x.Body.Crouch = false; x.PickupDoneAt = -1f; x.Target = null; } // stop mid-pickup
                            Mod.Trace($"{a.Name} spotted {b.Name} on their patch in {Regions.Name(group.Key)}: fight!");
                            return;
                        }
                        if (actA != null || actB != null) continue; // one near you, one away: they can't meet right now
                        if (Rng.NextDouble() >= st.OffscreenFightChance * (CheckSeconds / 60f)) continue;
                        var loser = PickLoser(a, b);
                        KnockOut(loser, loser == a ? b : a, null, now);
                        return;
                    }
            }
        }

        const float CheckSeconds = 2f;
        static readonly UnityEngine.AI.NavMeshPath _path = new();
        static readonly Dictionary<(HiredBum, HiredBum), float> _cooldown = new(); // pairs that couldn't reach each other

        // The incumbent knows the turf: 60% to keep it.
        static HiredBum PickLoser(HiredBum incumbent, HiredBum newcomer) => Rng.NextDouble() < 0.6 ? newcomer : incumbent;

        static void RunFight(float now)
        {
            var f = _fight;
            if (!f.A.Alive || !f.B.Alive || f.A.Hired == null || f.B.Hired == null || f.A.Hired.Region != f.B.Hired.Region)
            {
                End(f); return;
            }
            Vector3 pa = f.A.Position, pb = f.B.Position;
            float d = Vector3.Distance(pa, pb);

            if (f.BrawlUntil < 0f)
            {
                // Walk at each other.
                // Close the distance first; blows only once they're face to face.
                if (d < 1.6f) { f.BrawlUntil = now + BrawlSeconds; Stop(f.A); Stop(f.B); }
                else if (now - f.StartedAt > MeetTimeout)
                {
                    // Couldn't reach each other (a fence, a road...): back to work, and leave it a while.
                    _cooldown[(f.A.Hired, f.B.Hired)] = now + 120f;
                    Mod.Trace($"{f.A.Name} and {f.B.Name} couldn't reach each other; back to work");
                    End(f);
                }
                else { Approach(f.A, pb); Approach(f.B, pa); }
                return;
            }

            // Scuffle: face each other, bob and shove.
            Face(f.A, pb); Face(f.B, pa);
            if (now >= f.NextBob)
            {
                f.NextBob = now + 0.25f + (float)Rng.NextDouble() * 0.3f;
                f.A.Body.Crouch = Rng.NextDouble() < 0.12; f.B.Body.Crouch = Rng.NextDouble() < 0.12; // the odd duck, mostly punches
                var lunger = Rng.NextDouble() < 0.5 ? f.A : f.B;
                var other = lunger == f.A ? f.B : f.A;
                Swing(lunger.Body.Animator, other.Body.Animator);
                var dir = other.Position - lunger.Position; dir.y = 0;
                if (dir.sqrMagnitude > 0.36f) lunger.Body.Root.transform.position += dir.normalized * 0.12f; // keep ~0.6 m apart
            }
            if (now < f.BrawlUntil) return;

            var loser = PickLoser(f.A.Hired, f.B.Hired);
            var loserActor = loser == f.A.Hired ? f.A : f.B;
            var winner = loser == f.A.Hired ? f.B.Hired : f.A.Hired;
            var winnerActor = loser == f.A.Hired ? f.B : f.A;
            End(f);
            KnockOut(loser, winner, loserActor, now, winnerActor);
        }

        static void End(Fight f)
        {
            foreach (var a in new[] { f.A, f.B })
            {
                if (a?.Body == null) continue;
                a.Body.Crouch = false;
                a.NextDecisionAt = 0;
                try { if (a.Body.Agent != null && a.Body.Agent.isOnNavMesh) a.Body.Agent.isStopped = false; } catch { }
            }
            _fight = null;
        }

        // The avatar animator is the same one NPCs use when they fight you, so it has punch (and flinch) triggers.
        // Their exact names aren't known ahead of time: take them from the animator's own parameter list.
        static string[] _punch, _flinch;
        static void Swing(Animator attacker, Animator target)
        {
            try
            {
                if (attacker == null) return;
                if (_punch == null)
                {
                    var punch = new List<string>(); var flinch = new List<string>();
                    foreach (var p in attacker.parameters)
                    {
                        if (p.type != AnimatorControllerParameterType.Trigger) continue;
                        string n = p.name.ToLowerInvariant();
                        if (n.Contains("punch") || n.Contains("attack") || n.Contains("swing") || n.Contains("melee")) punch.Add(p.name);
                        else if (n.Contains("flinch") || n.Contains("hit") || n.Contains("stagger")) flinch.Add(p.name);
                    }
                    _punch = punch.ToArray(); _flinch = flinch.ToArray();
                    Mod.Log.Msg($"Bum fight animations: punch [{string.Join(", ", _punch)}], flinch [{string.Join(", ", _flinch)}]");
                }
                if (_punch.Length > 0) attacker.SetTrigger(_punch[Rng.Next(_punch.Length)]);
                if (target != null && _flinch.Length > 0 && Rng.NextDouble() < 0.6) target.SetTrigger(_flinch[Rng.Next(_flinch.Length)]);
            }
            catch (Exception e) { Mod.Log.Warning($"Bum punch failed: {e.Message}"); _punch = new string[0]; _flinch = new string[0]; }
        }

        static void Approach(BumActor a, Vector3 to)
        {
            try
            {
                var ag = a.Body.Agent;
                if (ag == null || !ag.isOnNavMesh) return;
                ag.isStopped = false;
                ag.speed = Mathf.Clamp(Mod.Settings.WorkSpeed, 0.2f, 3f);
                // Re-route twice a second, not every frame (replacing the path each frame kept them from moving).
                if (Time.unscaledTime < a.NextRouteAt && ag.hasPath) return;
                a.NextRouteAt = Time.unscaledTime + 0.5f;
                if (BumAvatar.WalkableTo(ag, to, _path)) ag.SetDestination(to); // (no route without a ladder: they stay put and the fight times out)
            }
            catch { }
        }

        static void Stop(BumActor a)
        {
            try { var ag = a.Body.Agent; if (ag != null && ag.isOnNavMesh) { ag.isStopped = true; ag.ResetPath(); } } catch { }
        }

        static void Face(BumActor a, Vector3 p)
        {
            var look = p - a.Position; look.y = 0;
            if (look.sqrMagnitude > 0.001f)
                a.Body.Root.transform.rotation = Quaternion.Slerp(a.Body.Root.transform.rotation, Quaternion.LookRotation(look), 0.25f);
        }

        /// <summary>The loser quits: pay what's owed, drop them from your crew, and leave them out cold for a bit.</summary>
        static void KnockOut(HiredBum loser, HiredBum winner, BumActor actor, float now, BumActor winnerActor = null)
        {
            // Out cold for a while (no work, no fights), then back on the job. Still on your crew.
            loser.OutColdUntil = GameClock.NextMorning(); // like any knocked-out townsperson: out until morning
            Store.MarkDirty();
            string where = Regions.Name(loser.Region);
            Mod.Log.Msg($"{winner.Name} knocked out {loser.Name} in {where}");
            Notify("Bum turf war", $"{winner.Name} knocked out {loser.Name} in {where}. {loser.Name} is out cold until morning.");

            if (actor == null) return;
            actor.KnockedOut = true;
            actor.KnockedOutUntil = now;
            var body = actor.Body;
            try { body.Crouch = false; if (body.Agent != null) body.Agent.enabled = false; } catch { } // the agent would stand them up
            // Drop like any knocked-out townsperson: the avatar's own ragdoll, pushed away from the winner.
            bool ragdolled = false;
            try
            {
                if (body.Avatar != null)
                {
                    var chest = actor.Position + Vector3.up * 1.2f;
                    var dir = winner != null && winnerActor != null && winnerActor.Alive ? actor.Position - winnerActor.Position : -body.Root.transform.forward;
                    dir.y = 0;
                    dir = (dir.sqrMagnitude > 0.001f ? dir.normalized : Vector3.back) * 6f;
                    // Bum copies have their colliders off and rigidbodies set not to collide (so they don't bump into
                    // things while walking). The ragdoll uses those same bone colliders: switch them back on, or the
                    // body drops straight through the ground.
                    foreach (var c in body.Visual.GetComponentsInChildren<Collider>(true))
                        if (c != null && !c.isTrigger && c.attachedRigidbody != null) c.enabled = true;
                    foreach (var rb in body.Visual.GetComponentsInChildren<Rigidbody>(true))
                        if (rb != null) rb.detectCollisions = true;
                    body.Avatar.EnableRagdollAndApplyForce(chest, dir);
                    // Make every ragdoll part solid and on the Default layer (the avatar's own layer may be set not to
                    // collide with the ground: ragdolls kept sinking ~2.5 m even with colliders on).
                    int rbs = 0, cols = 0, kin = 0;
                    var layers = new HashSet<string>();
                    foreach (var rb in body.Visual.GetComponentsInChildren<Rigidbody>(true))
                    {
                        if (rb == null) continue;
                        rbs++; if (rb.isKinematic) kin++;
                        layers.Add(LayerMask.LayerToName(rb.gameObject.layer));
                        rb.detectCollisions = true;
                        rb.gameObject.layer = 0;
                        foreach (var c in rb.GetComponents<Collider>()) if (c != null) { c.enabled = true; c.isTrigger = false; cols++; }
                    }
                    Mod.Log.Msg($"Ragdoll: {rbs} bodies ({kin} kinematic), {cols} colliders, layers were [{string.Join(", ", layers)}]");
                    ragdolled = body.Avatar.Ragdolled;
                    // The bum's animators would keep holding them upright over the ragdoll: switch them off.
                    if (ragdolled) foreach (var an in body.AllAnimators) if (an != null) an.enabled = false;
                    if (ragdolled && body.Animator != null) body.Animator.enabled = false;
                }
            }
            catch (Exception e) { Mod.Log.Warning($"Bum ragdoll failed: {e.Message}"); }
            if (!ragdolled)
            {
                // Fallback: fall flat on their back, pivoting at the feet (the root is at the feet).
                try
                {
                    var t = body.Root.transform;
                    t.rotation = Quaternion.AngleAxis(-90f, t.right) * t.rotation;
                    t.position += Vector3.up * 0.12f;
                    foreach (var an in body.AllAnimators) if (an != null) an.speed = 0f;
                }
                catch { }
            }
            actor.KoCheckAt = ragdolled ? now + 0.3f : -1f;
            Mod.Log.Msg($"{loser.Name} is out cold ({(ragdolled ? "ragdoll" : "fallback pose")})");
            Sleep(actor);
        }

        /// <summary>
        /// 1.5 s after a ragdoll knock-out: if the head is still up high the ragdoll didn't take, so lay them down.
        /// </summary>
        public static void CheckFallen(BumActor actor)
        {
            // Watched for 4 s after the knock-out: sinking is caught at once, still standing after 1.5 s.
            float since = Time.unscaledTime - actor.KnockedOutUntil;
            actor.KoCheckAt = since < 4f ? Time.unscaledTime + 0.3f : -1f;
            try
            {
                var body = actor.Body;
                var head = body.Animator != null ? body.Animator.GetBoneTransform(HumanBodyBones.Head) : null;
                float up = head != null ? head.position.y - body.Root.transform.position.y : 99f;
                if (up > -0.3f && (up < 1.2f || since < 1.5f)) // a standing head is ~1.6 m; a slumped ragdoll can rest ~0.9 m
                {
                    if (actor.KoCheckAt < 0) Mod.Log.Msg($"{actor.Name} is down (head {up:0.00} m up)");
                    return;
                }
                actor.KoCheckAt = -1f;
                Mod.Log.Msg(up <= -0.3f
                    ? $"{actor.Name}'s ragdoll sank into the ground (head {up:0.00} m); laying them down instead"
                    : $"{actor.Name}'s ragdoll didn't drop them (head {up:0.00} m up); laying them down instead");
                try { body.Avatar?.DisableRagdoll(); } catch { }
                var t = body.Root.transform;
                t.rotation = Quaternion.AngleAxis(-90f, t.right) * t.rotation;
                t.position += Vector3.up * 0.12f;
                foreach (var an in body.AllAnimators) if (an != null) { an.enabled = true; an.speed = 0f; }
            }
            catch (Exception e) { Mod.Log.Warning($"Knock-out check failed: {e.Message}"); }
        }

        /// <summary>A bum who's still out cold when you arrive: already lying down, asleep.</summary>
        public static void LayOut(BumActor actor)
        {
            actor.KnockedOut = true;
            actor.KnockedOutUntil = Time.unscaledTime;
            actor.KoCheckAt = -1f;
            try
            {
                var body = actor.Body;
                if (body.Agent != null) body.Agent.enabled = false;
                var t = body.Root.transform;
                t.rotation = Quaternion.AngleAxis(-90f, t.right) * t.rotation;
                t.position += Vector3.up * 0.12f;
                foreach (var an in body.AllAnimators) if (an != null) an.speed = 0f;
            }
            catch (Exception e) { Mod.Log.Warning($"Could not lay out {actor.Name}: {e.Message}"); }
            Sleep(actor);
        }

        /// <summary>The "Zzz" a knocked-out townsperson gets: borrowed from a real NPC's unconscious behaviour.</summary>
        static void Sleep(BumActor actor)
        {
            try
            {
                ParticleSystem template = null;
                foreach (var npc in BumAvatar.CachedNpcs)
                {
                    try { template = npc?.Behaviour?.UnconsciousBehaviour?.Particles; } catch { }
                    if (template != null) break;
                }
                if (template == null) { Mod.Log.Msg("No sleeping effect found to copy"); return; }
                var head = actor.Body.Animator != null ? actor.Body.Animator.GetBoneTransform(HumanBodyBones.Head) : null;
                var parent = head != null ? head : actor.Body.Root.transform;
                var fx = UnityEngine.Object.Instantiate(template.gameObject, parent);
                foreach (var mb in fx.GetComponentsInChildren<MonoBehaviour>(true)) if (mb != null) UnityEngine.Object.Destroy(mb);
                fx.transform.localPosition = Vector3.zero;
                fx.SetActive(true);
                foreach (var ps in fx.GetComponentsInChildren<ParticleSystem>(true)) ps.Play();
            }
            catch (Exception e) { Mod.Log.Warning($"Bum sleeping effect failed: {e.Message}"); }
        }

        public static void Notify(string title, string text)
        {
            // The game's notification didn't show up in testing (no error either), so always show our own message
            // on screen as well.
            BumUI.Toast(title, text);
            try
            {
                var nm = Singleton<Il2CppScheduleOne.UI.NotificationsManager>.Instance;
                if (nm != null) nm.SendNotification(title, text, null, 6f, true);
                else Mod.Log.Msg("Game notifications not available; showed the mod's own message");
            }
            catch (Exception e) { Mod.Log.Warning($"Notification failed: {e.Message}"); }
        }
    }
}
