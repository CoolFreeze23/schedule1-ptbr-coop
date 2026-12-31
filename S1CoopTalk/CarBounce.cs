using System;
using System.Collections.Generic;
using Il2CppScheduleOne.Vehicles;
using UnityEngine;
using Object = UnityEngine.Object;

namespace S1CoopTalk
{
    /// <summary>
    /// Lets the body of a standing car hop to the music. Only a stand-in moves: the car's own parts are hidden and copies of
    /// their meshes, without colliders or anything else, hop in their place. The car, its wheels, the seats and the camera
    /// never move, so nothing can be pushed, thrown or left crooked.
    /// </summary>
    public sealed class CarBounce
    {
        private const float Lift = 0.06f, Pitch = 2f, Roll = 1.1f, EaseIn = 0.4f, EaseOut = 0.25f, RefreshSeconds = 0.2f;
        // Hopping on every beat of a fast song looks nervous, a heavy car takes every second one.
        private const float FastTempo = 100f, PlainTempo = 90f, PunchUp = 8f, PunchDown = 2.5f;

        private sealed class Piece
        {
            public MeshRenderer Real, Copy;
        }

        private static bool _broken;

        private readonly List<Piece> _pieces = new List<Piece>();
        private readonly List<MeshRenderer> _hidden = new List<MeshRenderer>();
        private GameObject _body;
        private float _amount, _punch, _nextRefresh;

        public bool IsMoving => _body != null;

        /// <summary>Call it every frame while the car has a radio.</summary>
        /// <param name="punch">How loud the music is right now (0 to 1), below 0 when unknown.</param>
        public void Tick(LandVehicle car, bool wanted, Song song, float position, float punch)
        {
            if (car == null || car.vehicleModel == null || !car.vehicleModel.activeInHierarchy)
            {
                End();
                return;
            }
            if (_body == null && (!wanted || _broken))
                return;
            _amount = Mathf.MoveTowards(_amount, wanted ? 1f : 0f, Time.deltaTime / (wanted ? EaseIn : EaseOut));
            if (_amount <= 0f && !wanted)
            {
                End();
                return;
            }
            try
            {
                if (_body == null)
                    Build(car);
                if (Time.unscaledTime >= _nextRefresh)
                    Refresh(car);
                Hop(song, position, punch);
            }
            catch (Exception e)
            {
                // Better a car that stands still than one that stays hidden. The radio goes on without this.
                _broken = true;
                End();
                Mod.Log.Error("Cars don't bounce until the game restarts: " + e);
            }
        }

        private void Hop(Song song, float position, float punch)
        {
            bool steady = song != null && song.Tempo > 0f;
            float tempo = steady ? song.Tempo > FastTempo ? song.Tempo / 2f : song.Tempo : PlainTempo;
            float beat = Mathf.Max(0f, position - (steady ? song.FirstBeat : 0f)) * tempo / 60f;
            float hop = Mathf.Sin(Mathf.PI * Mathf.Repeat(beat, 1f));
            if (!steady && punch >= 0f)
            {
                _punch = Mathf.MoveTowards(_punch, punch, Time.deltaTime * (punch > _punch ? PunchUp : PunchDown));
                hop *= _punch;
            }
            float side = Mathf.FloorToInt(beat) % 2 == 0 ? -1f : 1f;
            _body.transform.localPosition = new Vector3(0f, Lift * hop * _amount, 0f);
            _body.transform.localRotation = Quaternion.Euler(Pitch * side * hop * _amount, 0f, Roll * Mathf.Sin(Mathf.PI * beat * 0.5f) * _amount);
        }

        private void Build(LandVehicle car)
        {
            _body = new GameObject("S1 Bouncing Body");
            _body.transform.SetParent(car.transform, false);
            foreach (MeshRenderer real in car.vehicleModel.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (!real.enabled || real.forceRenderingOff || IsOnWheel(real.transform))
                    continue;
                MeshFilter mesh = real.GetComponent<MeshFilter>();
                if (mesh == null || mesh.sharedMesh == null)
                    continue;
                _hidden.Add(real);
                // The coarser models for a distance stay hidden too, or they would show a second body that stands still.
                string name = real.name;
                if (name.Contains("LOD1") || name.Contains("LOD2") || name.Contains("LOD 1") || name.Contains("LOD 2"))
                    continue;
                var go = new GameObject(name) { layer = real.gameObject.layer };
                go.transform.SetParent(_body.transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh.sharedMesh;
                MeshRenderer copy = go.AddComponent<MeshRenderer>();
                copy.shadowCastingMode = real.shadowCastingMode;
                copy.receiveShadows = real.receiveShadows;
                copy.lightProbeUsage = real.lightProbeUsage;
                copy.reflectionProbeUsage = real.reflectionProbeUsage;
                copy.renderingLayerMask = real.renderingLayerMask;
                copy.sharedMaterials = real.sharedMaterials;
                _pieces.Add(new Piece { Real = real, Copy = copy });
            }
            Refresh(car);
            foreach (MeshRenderer real in _hidden)
                real.forceRenderingOff = true;
        }

        // By hand, because Unity's own search that includes switched off parents cannot be called from a mod.
        private static bool IsOnWheel(Transform part)
        {
            for (Transform t = part; t != null; t = t.parent)
                if (t.GetComponent<Il2CppScheduleOne.Vehicles.Wheel>() != null)
                    return true;
            return false;
        }

        // Brake lights and an open trunk show on the stand-in as well.
        private void Refresh(LandVehicle car)
        {
            _nextRefresh = Time.unscaledTime + RefreshSeconds;
            Transform root = car.transform;
            Quaternion back = Quaternion.Inverse(root.rotation);
            Vector3 size = root.lossyScale;
            foreach (Piece p in _pieces)
            {
                if (p.Real == null || p.Copy == null)
                    continue;
                bool visible = p.Real.enabled && p.Real.gameObject.activeInHierarchy;
                if (p.Copy.enabled != visible)
                    p.Copy.enabled = visible;
                if (!visible)
                    continue;
                if (p.Copy.sharedMaterial != p.Real.sharedMaterial)
                    p.Copy.sharedMaterials = p.Real.sharedMaterials;
                Transform from = p.Real.transform, to = p.Copy.transform;
                Vector3 scale = from.lossyScale;
                to.localPosition = root.InverseTransformPoint(from.position);
                to.localRotation = back * from.rotation;
                to.localScale = new Vector3(scale.x / size.x, scale.y / size.y, scale.z / size.z);
            }
        }

        /// <summary>Puts the car's own body back, exactly as it was.</summary>
        public void End()
        {
            foreach (MeshRenderer real in _hidden)
                if (real != null)
                    real.forceRenderingOff = false;
            _hidden.Clear();
            _pieces.Clear();
            if (_body != null)
                Object.Destroy(_body);
            _body = null;
            _amount = _punch = 0f;
        }
    }
}
