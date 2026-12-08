using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace USV.Simulation.Editor
{
    public static class VesselLidarVerification
    {
        [MenuItem("USV/LiDAR/Run Scan Verification (Play Mode)")]
        public static void Run()
        {
            if (!Application.isPlaying)
            {
                Debug.LogWarning("请先进入播放模式 (Play Mode)。");
                return;
            }
            var scene = SceneManager.CreateScene("LiDAR check " + Guid.NewGuid().ToString("N"),
                new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            try
            {
                var root = new GameObject("Test vessel");
                SceneManager.MoveGameObjectToScene(root, scene);
                root.AddComponent<Rigidbody>().isKinematic = true;
                var sensor = root.AddComponent<VesselLidar>();

                GameObject Box(string name, float z)
                {
                    var obj = new GameObject(name);
                    SceneManager.MoveGameObjectToScene(obj, scene);
                    obj.transform.position = Vector3.forward * z;
                    obj.AddComponent<BoxCollider>();
                    return obj;
                }

                Box("Own bow", 2f).transform.SetParent(root.transform, true);
                Box("Water", 4f).layer = LayerMask.NameToLayer("Water");
                Box("Trigger", 6f).GetComponent<BoxCollider>().isTrigger = true;
                var near = Box("Island", 10.5f);
                near.layer = LayerMask.NameToLayer("Island");
                Box("Other vessel", 20.5f).AddComponent<RadarObject>().category = RadarCategory.AllyUSV;
                Physics.SyncTransforms();
                sensor.ScanNow();
                Check(sensor.Samples[0].Category == RadarCategory.Island &&
                    Mathf.Abs(sensor.Samples[0].Distance - 10f) < 0.001f &&
                    Mathf.Abs(sensor.SectorDistances[0] - 0.2f) < 0.001f, "10 m / obstruction / filters");
                Check(!sensor.SectorHits[9] && sensor.SectorDistances[9] == 1f, "clear sector");
                root.transform.rotation = Quaternion.Euler(10f, 90f, 15f);
                Physics.SyncTransforms();
                sensor.ScanNow();
                Check(sensor.Samples[135].Category == RadarCategory.Island &&
                    Mathf.Abs(sensor.Samples[135].Direction.y) < 0.001f, "bearing and stabilization");
                near.SetActive(false);
                root.transform.rotation = Quaternion.identity;
                Physics.SyncTransforms();
                sensor.castRadius = 0.05f;
                sensor.ScanNow();
                Check(sensor.Samples[0].Category == RadarCategory.AllyUSV, "visible vessel / thick beam");
                sensor.maxRange = 12f;
                sensor.ScanNow();
                Check(!sensor.Samples[0].Hit, "range limit");
                sensor.enableNoise = true;
                sensor.dropoutProbability = 1f;
                sensor.ScanNow();
                Check(!sensor.Samples[0].Valid, "missing measurement");
                Debug.Log("LiDAR scan verification PASS");
            }
            finally { SceneManager.UnloadSceneAsync(scene); }
        }

        private static void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException("LiDAR scan verification: " + name);
        }
    }
}
