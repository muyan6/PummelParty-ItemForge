using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace ItemForge
{
    /// <summary>
    /// v1.2 自定义 Low-Poly 3D 道具模型引擎：
    /// 1. 优先加载 BepInEx/plugins/ItemForge/models/&lt;道具ID&gt;.obj（零外部依赖运行时 OBJ 解析，自动居中归一化）
    /// 2. 未放 .obj 时，按 kind 自动生成 30+ 套高辨识度程序化 Low-Poly 3D 组合模型，同时用于 heldPrefab（举起瞄准）与 recievePrefab（武器库悬浮/获得弹出）
    /// 3. 所有预制体挂在失活容器 _vault 下但自身 activeSelf=true，原生 UnityEngine.Object.Instantiate 克隆后自动激活显示，且复用 ForgeMaterialPool 零材质泄漏
    /// </summary>
    internal static class ForgeModelLibrary
    {
        private static GameObject _vault;
        private static readonly Dictionary<ulong, GameObject> PrefabCache = new Dictionary<ulong, GameObject>();

        private static Transform EnsureVault()
        {
            if (_vault == null)
            {
                _vault = new GameObject("ItemForge_ModelPrefabVault");
                _vault.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(_vault);
            }
            return _vault.transform;
        }

        internal static void ClearCache()
        {
            PrefabCache.Clear();
            if (_vault != null)
            {
                UnityEngine.Object.Destroy(_vault);
                _vault = null;
            }
        }

        internal static GameObject GetOrCreateModelPrefab(ForgeDef def)
        {
            if (def == null) return null;
            GameObject cached;
            if (PrefabCache.TryGetValue(def.id, out cached) && cached != null)
                return cached;

            var vault = EnsureVault();
            Color accent = ParseAccentColor(def.color, DefaultColorForKind(def.kind));

            GameObject root = null;
            // 1. 优先尝试加载用户自定义 .obj 低模（models/<id>.obj）
            try
            {
                string objPath = Path.Combine(ForgePaths.ModelsDir, def.id + ".obj");
                if (File.Exists(objPath))
                    root = BuildFromObjFile(objPath, "ForgeObj_" + def.id, accent);
            }
            catch (Exception e)
            {
                ItemForgePlugin.Log.LogWarning("[ItemForge] 自定义 .obj 模型加载失败 id=" + def.id + ": " + e.Message);
            }

            // 2. 回退到内置程序化 Low-Poly 3D 组合模型
            if (root == null)
                root = BuildProceduralModel(def.kind ?? "", accent, "ForgeModel_" + def.id);

            root.transform.SetParent(vault, false);
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;
            root.SetActive(true); // activeSelf=true，父级 _vault.activeSelf=false => 隐藏模板但 Instantiate 后自动激活！

            PrefabCache[def.id] = root;
            return root;
        }

        // ============================ 运行时 .OBJ 低模解析器 ============================
        private static GameObject BuildFromObjFile(string filePath, string name, Color accent)
        {
            var rawVerts = new List<Vector3>();
            var verts = new List<Vector3>();
            var tris = new List<int>();

            using (var sr = new StreamReader(filePath))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (line.Length < 3 || line[0] == '#') continue;
                    if (line[0] == 'v' && line[1] == ' ')
                    {
                        var parts = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 4)
                        {
                            float x, y, z;
                            if (float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out x) &&
                                float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out y) &&
                                float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out z))
                            {
                                rawVerts.Add(new Vector3(x, y, z));
                            }
                        }
                    }
                    else if (line[0] == 'f' && line[1] == ' ')
                    {
                        var parts = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length < 4) continue;
                        var poly = new List<int>();
                        for (int i = 1; i < parts.Length; i++)
                        {
                            string token = parts[i];
                            int slash = token.IndexOf('/');
                            string vStr = slash >= 0 ? token.Substring(0, slash) : token;
                            int idx;
                            if (!int.TryParse(vStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out idx)) continue;
                            if (idx < 0) idx = rawVerts.Count + idx;
                            else idx = idx - 1;
                            if (idx >= 0 && idx < rawVerts.Count)
                                poly.Add(idx);
                        }
                        if (poly.Count >= 3)
                        {
                            // 扇形三角化（支持三角形、四边形与多边形面，保持硬边 Low-Poly 质感）
                            for (int k = 1; k + 1 < poly.Count; k++)
                            {
                                if (verts.Count + 3 > 60000) break;
                                int baseIdx = verts.Count;
                                verts.Add(rawVerts[poly[0]]);
                                verts.Add(rawVerts[poly[k]]);
                                verts.Add(rawVerts[poly[k + 1]]);
                                tris.Add(baseIdx);
                                tris.Add(baseIdx + 1);
                                tris.Add(baseIdx + 2);
                            }
                        }
                    }
                }
            }

            if (verts.Count < 3 || tris.Count < 3) return null;

            // 自动居中并归一化包围盒至 ~0.85 单位，适配手持与武器库展示
            Vector3 min = verts[0];
            Vector3 max = verts[0];
            for (int i = 1; i < verts.Count; i++)
            {
                min = Vector3.Min(min, verts[i]);
                max = Vector3.Max(max, verts[i]);
            }
            Vector3 center = (min + max) * 0.5f;
            Vector3 size = max - min;
            float maxAxis = Mathf.Max(0.001f, Mathf.Max(size.x, Mathf.Max(size.y, size.z)));
            float scale = 0.85f / maxAxis;
            for (int i = 0; i < verts.Count; i++)
                verts[i] = (verts[i] - center) * scale;

            var mesh = new Mesh();
            mesh.name = name + "_Mesh";
            mesh.vertices = verts.ToArray();
            mesh.triangles = tris.ToArray();
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            var root = new GameObject(name);
            var mf = root.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            var mr = root.AddComponent<MeshRenderer>();
            mr.sharedMaterial = ForgeMaterialPool.GetOrCreate(accent, false);
            return root;
        }

        // ============================ 程序化 Low-Poly 组合模型构建器 ============================
        private static GameObject Part(Transform parent, PrimitiveType type, Vector3 pos, Vector3 scale, Color color, bool emissive = false, Vector3 rot = default(Vector3))
        {
            var go = GameObject.CreatePrimitive(type);
            var col = go.GetComponent<Collider>();
            if (col != null) UnityEngine.Object.DestroyImmediate(col);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.Euler(rot);
            go.transform.localScale = scale;
            var r = go.GetComponent<Renderer>();
            if (r != null) r.sharedMaterial = ForgeMaterialPool.GetOrCreate(color, emissive);
            return go;
        }

        private static GameObject BuildProceduralModel(string kind, Color accent, string name)
        {
            var root = new GameObject(name);
            var t = root.transform;
            Color gold = new Color(1f, 0.82f, 0.14f);
            Color dark = new Color(0.14f, 0.13f, 0.16f);
            Color steel = new Color(0.76f, 0.80f, 0.86f);
            Color white = new Color(0.97f, 0.96f, 0.93f);
            Color crimson = new Color(0.94f, 0.22f, 0.18f);
            Color cyan = new Color(0.12f, 0.84f, 1f);
            Color violet = new Color(0.62f, 0.22f, 0.98f);
            Color green = new Color(0.14f, 0.84f, 0.44f);
            Color orange = new Color(1f, 0.52f, 0.08f);

            switch (kind)
            {
                case "chicken_curse": // 大公鸡玩偶
                    Part(t, PrimitiveType.Sphere, new Vector3(0f, -0.05f, 0f), new Vector3(0.46f, 0.40f, 0.54f), new Color(1f, 0.94f, 0.72f));
                    Part(t, PrimitiveType.Sphere, new Vector3(0f, 0.24f, 0.20f), new Vector3(0.28f, 0.28f, 0.28f), white);
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0.42f, 0.20f), new Vector3(0.08f, 0.16f, 0.20f), crimson, true);
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0.22f, 0.38f), new Vector3(0.12f, 0.09f, 0.18f), orange);
                    Part(t, PrimitiveType.Cube, new Vector3(-0.28f, 0.0f, 0f), new Vector3(0.10f, 0.22f, 0.30f), accent, false, new Vector3(0f, 0f, 18f));
                    Part(t, PrimitiveType.Cube, new Vector3(0.28f, 0.0f, 0f), new Vector3(0.10f, 0.22f, 0.30f), accent, false, new Vector3(0f, 0f, -18f));
                    break;

                case "flatten_pancake": // 平底锅 + 煎饼
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0f, 0.08f), new Vector3(0.62f, 0.06f, 0.62f), dark);
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.05f, 0.08f), new Vector3(0.46f, 0.03f, 0.46f), new Color(0.95f, 0.76f, 0.36f));
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0.08f, 0.08f), new Vector3(0.14f, 0.05f, 0.14f), gold, true);
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0.02f, -0.40f), new Vector3(0.12f, 0.07f, 0.44f), accent);
                    break;

                case "sky_drop":
                case "rocket_boots":
                case "warp_goal": // 双喷火箭筒
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.05f, 0f), new Vector3(0.32f, 0.38f, 0.32f), white);
                    Part(t, PrimitiveType.Sphere, new Vector3(0f, 0.44f, 0f), new Vector3(0.30f, 0.34f, 0.30f), crimson, true);
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.14f, 0f), new Vector3(0.35f, 0.08f, 0.35f), accent, true);
                    Part(t, PrimitiveType.Cube, new Vector3(-0.22f, -0.22f, 0f), new Vector3(0.18f, 0.24f, 0.06f), crimson);
                    Part(t, PrimitiveType.Cube, new Vector3(0.22f, -0.22f, 0f), new Vector3(0.18f, 0.24f, 0.06f), crimson);
                    Part(t, PrimitiveType.Sphere, new Vector3(0f, -0.38f, 0f), new Vector3(0.22f, 0.26f, 0.22f), orange, true);
                    break;

                case "arc_yeet":
                case "ragdoll_launch": // 彩虹弹簧拳击手套
                    Part(t, PrimitiveType.Sphere, new Vector3(0f, 0.16f, 0.14f), new Vector3(0.46f, 0.38f, 0.48f), accent, true);
                    Part(t, PrimitiveType.Sphere, new Vector3(-0.22f, 0.10f, 0.18f), new Vector3(0.18f, 0.16f, 0.22f), crimson, true);
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.10f, -0.18f), new Vector3(0.28f, 0.10f, 0.28f), white, false, new Vector3(90f, 0f, 0f));
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.08f, -0.36f), new Vector3(0.14f, 0.16f, 0.14f), gold, true, new Vector3(90f, 0f, 0f));
                    break;

                case "boing_bounce": // 黄金跳跳弹簧
                    for (int i = 0; i < 4; i++)
                        Part(t, PrimitiveType.Cylinder, new Vector3(0f, -0.26f + i * 0.16f, 0f), new Vector3(0.36f, 0.045f, 0.36f), i % 2 == 0 ? gold : accent, true, new Vector3(8f, 0f, i % 2 == 0 ? 12f : -12f));
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0.34f, 0.04f), new Vector3(0.34f, 0.16f, 0.46f), crimson);
                    break;

                case "shrink_ant": // 缩小射线枪
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0.12f, 0.06f), new Vector3(0.22f, 0.22f, 0.54f), dark);
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.12f, 0.38f), new Vector3(0.14f, 0.18f, 0.14f), cyan, true, new Vector3(90f, 0f, 0f));
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.12f, 0.26f), new Vector3(0.26f, 0.03f, 0.26f), accent, true, new Vector3(90f, 0f, 0f));
                    Part(t, PrimitiveType.Cube, new Vector3(0f, -0.14f, -0.12f), new Vector3(0.14f, 0.32f, 0.16f), accent, false, new Vector3(-16f, 0f, 0f));
                    break;

                case "giant_inflate": // 充气气球 + 气筒
                    Part(t, PrimitiveType.Sphere, new Vector3(0f, 0.20f, 0f), new Vector3(0.56f, 0.62f, 0.56f), accent, true);
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, -0.22f, 0f), new Vector3(0.10f, 0.16f, 0.10f), white);
                    Part(t, PrimitiveType.Cube, new Vector3(0f, -0.34f, 0f), new Vector3(0.34f, 0.08f, 0.10f), crimson);
                    break;

                case "tornado_spin": // 旋转陀螺
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.26f, 0f), new Vector3(0.58f, 0.06f, 0.58f), cyan, true);
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.08f, 0f), new Vector3(0.44f, 0.08f, 0.44f), accent, true);
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, -0.10f, 0f), new Vector3(0.26f, 0.08f, 0.26f), violet, true);
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, -0.28f, 0f), new Vector3(0.08f, 0.14f, 0.08f), steel);
                    break;

                case "iron_ball": // 囚犯铁球链
                    Part(t, PrimitiveType.Sphere, new Vector3(0f, -0.12f, 0f), new Vector3(0.52f, 0.52f, 0.52f), dark);
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.20f, 0f), new Vector3(0.14f, 0.14f, 0.14f), steel);
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0.36f, 0f), new Vector3(0.28f, 0.09f, 0.28f), accent, false, new Vector3(0f, 45f, 0f));
                    break;

                case "meteor_slam": // 烈焰陨石
                    Part(t, PrimitiveType.Sphere, Vector3.zero, new Vector3(0.52f, 0.48f, 0.54f), new Color(0.28f, 0.16f, 0.14f));
                    Part(t, PrimitiveType.Cube, new Vector3(0.18f, 0.16f, 0.12f), Vector3.one * 0.24f, orange, true, new Vector3(30f, 40f, 20f));
                    Part(t, PrimitiveType.Cube, new Vector3(-0.18f, -0.12f, 0.16f), Vector3.one * 0.22f, crimson, true, new Vector3(15f, 25f, 45f));
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0.20f, -0.18f), Vector3.one * 0.22f, gold, true, new Vector3(45f, 10f, 35f));
                    break;

                case "hot_potato_bomb":
                case "board_mine": // 炸弹 / 地雷
                    if (kind == "board_mine")
                    {
                        Part(t, PrimitiveType.Cylinder, new Vector3(0f, -0.08f, 0f), new Vector3(0.64f, 0.12f, 0.64f), dark);
                        Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.06f, 0f), new Vector3(0.28f, 0.08f, 0.28f), crimson, true);
                        for (int i = 0; i < 6; i++)
                        {
                            float a = i * Mathf.PI / 3f;
                            Part(t, PrimitiveType.Cube, new Vector3(Mathf.Cos(a) * 0.30f, 0.02f, Mathf.Sin(a) * 0.30f), new Vector3(0.08f, 0.14f, 0.08f), gold, true);
                        }
                    }
                    else
                    {
                        Part(t, PrimitiveType.Sphere, new Vector3(0f, -0.06f, 0f), new Vector3(0.52f, 0.52f, 0.52f), dark);
                        Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.24f, 0f), new Vector3(0.18f, 0.08f, 0.18f), steel);
                        Part(t, PrimitiveType.Cylinder, new Vector3(0.08f, 0.36f, 0f), new Vector3(0.05f, 0.14f, 0.05f), new Color(0.85f, 0.72f, 0.45f), false, new Vector3(0f, 0f, -25f));
                        Part(t, PrimitiveType.Sphere, new Vector3(0.16f, 0.46f, 0f), Vector3.one * 0.15f, orange, true);
                    }
                    break;

                case "cursed_present":
                case "mystery_gift":
                case "trojan_item": // 丝带礼盒 / 木马箱
                    Part(t, PrimitiveType.Cube, Vector3.zero, new Vector3(0.48f, 0.46f, 0.48f), accent);
                    Part(t, PrimitiveType.Cube, Vector3.zero, new Vector3(0.51f, 0.49f, 0.11f), gold, true);
                    Part(t, PrimitiveType.Cube, Vector3.zero, new Vector3(0.11f, 0.49f, 0.51f), gold, true);
                    Part(t, PrimitiveType.Cube, new Vector3(-0.10f, 0.30f, 0f), new Vector3(0.18f, 0.12f, 0.14f), kind == "trojan_item" ? violet : crimson, true, new Vector3(0f, 0f, 25f));
                    Part(t, PrimitiveType.Cube, new Vector3(0.10f, 0.30f, 0f), new Vector3(0.18f, 0.12f, 0.14f), kind == "trojan_item" ? violet : crimson, true, new Vector3(0f, 0f, -25f));
                    break;

                case "black_hole": // 引力黑洞
                    Part(t, PrimitiveType.Sphere, Vector3.zero, Vector3.one * 0.44f, new Color(0.04f, 0.02f, 0.08f));
                    Part(t, PrimitiveType.Cylinder, Vector3.zero, new Vector3(0.84f, 0.025f, 0.84f), violet, true, new Vector3(24f, 0f, 18f));
                    Part(t, PrimitiveType.Cylinder, Vector3.zero, new Vector3(0.66f, 0.03f, 0.66f), cyan, true, new Vector3(-20f, 0f, -15f));
                    break;

                case "nuke": // 核弹警告桶
                    Part(t, PrimitiveType.Cylinder, Vector3.zero, new Vector3(0.46f, 0.34f, 0.46f), gold, true);
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.22f, 0f), new Vector3(0.49f, 0.05f, 0.49f), dark);
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, -0.22f, 0f), new Vector3(0.49f, 0.05f, 0.49f), dark);
                    Part(t, PrimitiveType.Sphere, new Vector3(0f, 0.36f, 0f), Vector3.one * 0.24f, green, true);
                    break;

                case "smite": // 雷神闪电权杖
                    Part(t, PrimitiveType.Cube, new Vector3(0.08f, 0.24f, 0f), new Vector3(0.16f, 0.36f, 0.12f), gold, true, new Vector3(0f, 0f, -24f));
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0.02f, 0f), new Vector3(0.32f, 0.13f, 0.12f), cyan, true);
                    Part(t, PrimitiveType.Cube, new Vector3(-0.08f, -0.22f, 0f), new Vector3(0.14f, 0.36f, 0.12f), gold, true, new Vector3(0f, 0f, -24f));
                    break;

                case "cactus":
                case "cactus_party": // 战术仙人掌盆栽
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, -0.28f, 0f), new Vector3(0.36f, 0.14f, 0.36f), new Color(0.76f, 0.38f, 0.22f));
                    Part(t, PrimitiveType.Capsule, new Vector3(0f, 0.08f, 0f), new Vector3(0.24f, 0.28f, 0.24f), green);
                    Part(t, PrimitiveType.Capsule, new Vector3(-0.22f, 0.14f, 0f), new Vector3(0.13f, 0.16f, 0.13f), green, false, new Vector3(0f, 0f, 35f));
                    Part(t, PrimitiveType.Capsule, new Vector3(0.22f, 0.08f, 0f), new Vector3(0.13f, 0.16f, 0.13f), green, false, new Vector3(0f, 0f, -35f));
                    Part(t, PrimitiveType.Sphere, new Vector3(0f, 0.40f, 0f), Vector3.one * 0.14f, new Color(1f, 0.35f, 0.68f), true);
                    break;

                case "russian_roulette":
                case "snipe": // 左轮 / 狙击枪
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.14f, 0.20f), new Vector3(0.11f, 0.34f, 0.11f), steel, false, new Vector3(90f, 0f, 0f));
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.10f, -0.06f), new Vector3(0.24f, 0.12f, 0.24f), gold, true, new Vector3(90f, 0f, 0f));
                    Part(t, PrimitiveType.Cube, new Vector3(0f, -0.14f, -0.22f), new Vector3(0.12f, 0.32f, 0.15f), new Color(0.45f, 0.24f, 0.12f), false, new Vector3(-22f, 0f, 0f));
                    if (kind == "snipe")
                        Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.28f, 0.06f), new Vector3(0.10f, 0.22f, 0.10f), accent, true, new Vector3(90f, 0f, 0f));
                    break;

                case "execute": // 死神镰刀
                    Part(t, PrimitiveType.Cylinder, new Vector3(-0.08f, -0.02f, 0f), new Vector3(0.08f, 0.46f, 0.08f), dark, false, new Vector3(0f, 0f, -12f));
                    Part(t, PrimitiveType.Cube, new Vector3(0.16f, 0.34f, 0f), new Vector3(0.46f, 0.13f, 0.06f), steel, false, new Vector3(0f, 0f, -18f));
                    Part(t, PrimitiveType.Cube, new Vector3(0.36f, 0.18f, 0f), new Vector3(0.20f, 0.10f, 0.06f), crimson, true, new Vector3(0f, 0f, -68f));
                    break;

                case "exact_dice":
                case "extreme_dice": // 精准遥控骰 / 鬼骰
                    Part(t, PrimitiveType.Cube, Vector3.zero, Vector3.one * 0.46f, kind == "extreme_dice" ? crimson : white, false);
                    Color pip = kind == "extreme_dice" ? gold : dark;
                    Part(t, PrimitiveType.Sphere, new Vector3(0f, 0.24f, 0f), Vector3.one * 0.09f, pip, kind == "extreme_dice");
                    Part(t, PrimitiveType.Sphere, new Vector3(-0.12f, 0.24f, -0.12f), Vector3.one * 0.08f, pip, kind == "extreme_dice");
                    Part(t, PrimitiveType.Sphere, new Vector3(0.12f, 0.24f, 0.12f), Vector3.one * 0.08f, pip, kind == "extreme_dice");
                    Part(t, PrimitiveType.Sphere, new Vector3(0f, 0f, 0.24f), Vector3.one * 0.10f, accent, true);
                    if (kind == "exact_dice")
                    {
                        Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.36f, 0f), new Vector3(0.04f, 0.16f, 0.04f), steel);
                        Part(t, PrimitiveType.Sphere, new Vector3(0f, 0.50f, 0f), Vector3.one * 0.12f, cyan, true);
                    }
                    break;

                case "extra_turn": // 金色时间怀表
                    Part(t, PrimitiveType.Cylinder, Vector3.zero, new Vector3(0.56f, 0.10f, 0.56f), gold, true, new Vector3(90f, 0f, 0f));
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0f, 0.04f), new Vector3(0.44f, 0.08f, 0.44f), white, false, new Vector3(90f, 0f, 0f));
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0.08f, 0.10f), new Vector3(0.04f, 0.18f, 0.03f), dark);
                    Part(t, PrimitiveType.Cube, new Vector3(0.08f, 0f, 0.10f), new Vector3(0.16f, 0.04f, 0.03f), crimson);
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.34f, 0f), new Vector3(0.14f, 0.07f, 0.14f), gold, true);
                    break;

                case "reverse_move": // 红白倒车路牌
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, -0.22f, 0f), new Vector3(0.08f, 0.28f, 0.08f), steel);
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0.14f, 0f), new Vector3(0.44f, 0.44f, 0.08f), crimson, true, new Vector3(0f, 0f, 45f));
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0.14f, 0.06f), new Vector3(0.28f, 0.09f, 0.04f), white);
                    Part(t, PrimitiveType.Cube, new Vector3(-0.12f, 0.14f, 0.06f), new Vector3(0.12f, 0.18f, 0.04f), white, false, new Vector3(0f, 0f, 45f));
                    break;

                case "spell_reflect": // 因果律反弹镜
                    Part(t, PrimitiveType.Cylinder, Vector3.zero, new Vector3(0.62f, 0.07f, 0.62f), gold, true, new Vector3(90f, 0f, 0f));
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0f, 0.03f), new Vector3(0.48f, 0.06f, 0.48f), cyan, true, new Vector3(90f, 0f, 0f));
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, -0.38f, 0f), new Vector3(0.10f, 0.16f, 0.10f), gold);
                    break;

                case "scapegoat_doll": // 替死稻草人偶
                    Part(t, PrimitiveType.Sphere, new Vector3(0f, 0.24f, 0f), Vector3.one * 0.28f, new Color(0.92f, 0.78f, 0.56f));
                    Part(t, PrimitiveType.Cube, new Vector3(0f, -0.06f, 0f), new Vector3(0.24f, 0.36f, 0.16f), accent);
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0.04f, 0f), new Vector3(0.60f, 0.10f, 0.10f), new Color(0.92f, 0.78f, 0.56f));
                    Part(t, PrimitiveType.Sphere, new Vector3(-0.06f, 0.26f, 0.13f), Vector3.one * 0.05f, dark);
                    Part(t, PrimitiveType.Sphere, new Vector3(0.06f, 0.26f, 0.13f), Vector3.one * 0.05f, dark);
                    break;

                case "soul_link": // 同命紫电锁链
                    Part(t, PrimitiveType.Cube, new Vector3(-0.18f, 0f, 0f), new Vector3(0.30f, 0.14f, 0.30f), violet, true, new Vector3(0f, 45f, 20f));
                    Part(t, PrimitiveType.Cube, new Vector3(0.18f, 0f, 0f), new Vector3(0.30f, 0.14f, 0.30f), cyan, true, new Vector3(0f, 45f, -20f));
                    Part(t, PrimitiveType.Cylinder, Vector3.zero, new Vector3(0.10f, 0.24f, 0.10f), gold, true, new Vector3(0f, 0f, 90f));
                    break;

                case "toll_gate": // 红白收费站栏杆
                    Part(t, PrimitiveType.Cube, new Vector3(-0.24f, -0.06f, 0f), new Vector3(0.18f, 0.50f, 0.18f), gold, true);
                    Part(t, PrimitiveType.Cube, new Vector3(0.12f, 0.14f, 0f), new Vector3(0.64f, 0.10f, 0.08f), crimson, true, new Vector3(0f, 0f, 14f));
                    Part(t, PrimitiveType.Cube, new Vector3(0.04f, 0.12f, 0.01f), new Vector3(0.14f, 0.11f, 0.09f), white, false, new Vector3(0f, 0f, 14f));
                    Part(t, PrimitiveType.Cube, new Vector3(0.28f, 0.18f, 0.01f), new Vector3(0.14f, 0.11f, 0.09f), white, false, new Vector3(0f, 0f, 14f));
                    break;

                case "ghost_cloak": // 幽灵隐身斗篷
                    Part(t, PrimitiveType.Sphere, new Vector3(0f, 0.18f, 0f), new Vector3(0.42f, 0.42f, 0.42f), new Color(0.84f, 0.96f, 1f), true);
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, -0.10f, 0f), new Vector3(0.42f, 0.22f, 0.42f), new Color(0.74f, 0.92f, 1f), true);
                    Part(t, PrimitiveType.Sphere, new Vector3(-0.10f, 0.20f, 0.18f), Vector3.one * 0.08f, dark);
                    Part(t, PrimitiveType.Sphere, new Vector3(0.10f, 0.20f, 0.18f), Vector3.one * 0.08f, dark);
                    break;

                case "teleport":
                case "swap":
                case "chaos_swap":
                case "banish_start":
                case "move_goal": // 双色传送门环
                    Part(t, PrimitiveType.Cylinder, new Vector3(-0.12f, 0f, 0f), new Vector3(0.56f, 0.06f, 0.56f), cyan, true, new Vector3(90f, 20f, 0f));
                    Part(t, PrimitiveType.Cylinder, new Vector3(0.12f, 0f, 0f), new Vector3(0.56f, 0.06f, 0.56f), orange, true, new Vector3(90f, -20f, 0f));
                    Part(t, PrimitiveType.Sphere, Vector3.zero, Vector3.one * 0.24f, white, true);
                    break;

                case "heal":
                case "full_heal":
                case "cleanse":
                case "hp_swap": // 医疗急救箱
                    Part(t, PrimitiveType.Cube, new Vector3(0f, -0.04f, 0f), new Vector3(0.54f, 0.40f, 0.32f), white);
                    Part(t, PrimitiveType.Cube, new Vector3(0f, -0.04f, 0.17f), new Vector3(0.24f, 0.09f, 0.04f), kind == "cleanse" ? cyan : crimson, true);
                    Part(t, PrimitiveType.Cube, new Vector3(0f, -0.04f, 0.17f), new Vector3(0.09f, 0.24f, 0.04f), kind == "cleanse" ? cyan : crimson, true);
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0.22f, 0f), new Vector3(0.24f, 0.08f, 0.08f), accent);
                    break;

                case "shield":
                case "thorns_armor": // 骑士盾牌 / 荆棘反甲
                    Part(t, PrimitiveType.Cube, Vector3.zero, new Vector3(0.48f, 0.56f, 0.12f), accent);
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0f, 0.06f), new Vector3(0.36f, 0.42f, 0.06f), kind == "thorns_armor" ? green : gold, true);
                    if (kind == "thorns_armor")
                    {
                        Part(t, PrimitiveType.Sphere, new Vector3(-0.14f, 0.14f, 0.14f), Vector3.one * 0.11f, gold, true);
                        Part(t, PrimitiveType.Sphere, new Vector3(0.14f, 0.14f, 0.14f), Vector3.one * 0.11f, gold, true);
                        Part(t, PrimitiveType.Sphere, new Vector3(0f, -0.14f, 0.14f), Vector3.one * 0.11f, gold, true);
                    }
                    break;

                case "trophy":
                case "trophy_steal": // 黄金奖杯
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.18f, 0f), new Vector3(0.42f, 0.22f, 0.42f), gold, true);
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, -0.10f, 0f), new Vector3(0.12f, 0.16f, 0.12f), gold);
                    Part(t, PrimitiveType.Cube, new Vector3(0f, -0.28f, 0f), new Vector3(0.38f, 0.14f, 0.38f), dark);
                    Part(t, PrimitiveType.Cube, new Vector3(-0.26f, 0.18f, 0f), new Vector3(0.12f, 0.20f, 0.08f), gold, true);
                    Part(t, PrimitiveType.Cube, new Vector3(0.26f, 0.18f, 0f), new Vector3(0.12f, 0.20f, 0.08f), gold, true);
                    break;

                case "gamble_gold":
                case "chaos_roulette":
                case "minigame_wager": // 命运大转盘
                    Part(t, PrimitiveType.Cylinder, Vector3.zero, new Vector3(0.64f, 0.09f, 0.64f), gold, true, new Vector3(90f, 0f, 0f));
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0f, 0.06f), new Vector3(0.54f, 0.10f, 0.04f), crimson, true);
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0f, 0.06f), new Vector3(0.10f, 0.54f, 0.04f), cyan, true);
                    Part(t, PrimitiveType.Sphere, new Vector3(0f, 0f, 0.09f), Vector3.one * 0.16f, white, true);
                    break;

                case "gold":
                case "steal":
                case "drain":
                case "robin_hood":
                case "tax_redistribute":
                case "key_rain":
                case "burn_gold": // 黄金大钥匙
                    Part(t, PrimitiveType.Cylinder, new Vector3(-0.22f, 0f, 0f), new Vector3(0.34f, 0.09f, 0.34f), gold, true, new Vector3(90f, 0f, 0f));
                    Part(t, PrimitiveType.Cube, new Vector3(0.12f, 0f, 0f), new Vector3(0.46f, 0.09f, 0.09f), gold, true);
                    Part(t, PrimitiveType.Cube, new Vector3(0.24f, -0.10f, 0f), new Vector3(0.08f, 0.14f, 0.08f), accent, true);
                    Part(t, PrimitiveType.Cube, new Vector3(0.36f, -0.12f, 0f), new Vector3(0.08f, 0.18f, 0.08f), accent, true);
                    break;

                case "bounty_mark":
                case "key_parasite":
                case "blood_pact":
                case "vampire": // 猩红圣杯 / 蛊罐 / 悬赏令
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, -0.04f, 0f), new Vector3(0.38f, 0.28f, 0.38f), kind == "key_parasite" ? violet : crimson, true);
                    Part(t, PrimitiveType.Cylinder, new Vector3(0f, 0.26f, 0f), new Vector3(0.26f, 0.07f, 0.26f), gold, true);
                    Part(t, PrimitiveType.Sphere, new Vector3(0f, 0.38f, 0f), Vector3.one * 0.16f, accent, true);
                    break;

                case "skip":
                case "mass_skip":
                case "mute":
                case "mass_mute": // 封印大锁
                    Part(t, PrimitiveType.Cube, new Vector3(0f, -0.10f, 0f), new Vector3(0.46f, 0.38f, 0.22f), accent);
                    Part(t, PrimitiveType.Cube, new Vector3(-0.14f, 0.20f, 0f), new Vector3(0.08f, 0.26f, 0.08f), steel);
                    Part(t, PrimitiveType.Cube, new Vector3(0.14f, 0.20f, 0f), new Vector3(0.08f, 0.26f, 0.08f), steel);
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0.32f, 0f), new Vector3(0.36f, 0.08f, 0.08f), steel);
                    Part(t, PrimitiveType.Sphere, new Vector3(0f, -0.10f, 0.13f), Vector3.one * 0.10f, gold, true);
                    break;

                case "rob_item":
                case "bag_shuffle":
                case "item_clone":
                case "hitchhike_leash": // 磁吸爪 / 复印机 / 牵引套索
                    Part(t, PrimitiveType.Cube, Vector3.zero, new Vector3(0.48f, 0.34f, 0.42f), accent);
                    Part(t, PrimitiveType.Cube, new Vector3(0f, 0.22f, 0f), new Vector3(0.36f, 0.10f, 0.30f), cyan, true);
                    Part(t, PrimitiveType.Cylinder, new Vector3(-0.22f, -0.02f, 0.22f), new Vector3(0.14f, 0.12f, 0.14f), gold, true, new Vector3(90f, 0f, 0f));
                    Part(t, PrimitiveType.Cylinder, new Vector3(0.22f, -0.02f, 0.22f), new Vector3(0.14f, 0.12f, 0.14f), gold, true, new Vector3(90f, 0f, 0f));
                    break;

                default: // 通用炫彩星晶道具
                    Part(t, PrimitiveType.Cube, Vector3.zero, Vector3.one * 0.42f, accent, true, new Vector3(45f, 45f, 0f));
                    Part(t, PrimitiveType.Cylinder, Vector3.zero, new Vector3(0.62f, 0.04f, 0.62f), gold, true);
                    break;
            }
            return root;
        }

        private static Color ParseAccentColor(string hex, Color fallback)
        {
            if (string.IsNullOrEmpty(hex)) return fallback;
            Color c;
            if (ColorUtility.TryParseHtmlString(hex.StartsWith("#") ? hex : ("#" + hex), out c))
                return c;
            return fallback;
        }

        private static Color DefaultColorForKind(string kind)
        {
            if (string.IsNullOrEmpty(kind)) return new Color(1f, 0.72f, 0.14f);
            if (kind.Contains("heal") || kind.Contains("cactus") || kind.Contains("thorns")) return new Color(0.16f, 0.84f, 0.46f);
            if (kind.Contains("gold") || kind.Contains("trophy") || kind.Contains("key") || kind.Contains("wager")) return new Color(1f, 0.80f, 0.14f);
            if (kind.Contains("black") || kind.Contains("soul") || kind.Contains("parasite") || kind.Contains("trojan")) return new Color(0.62f, 0.22f, 0.96f);
            if (kind.Contains("ghost") || kind.Contains("exact") || kind.Contains("reflect") || kind.Contains("teleport")) return new Color(0.14f, 0.82f, 1f);
            return new Color(1f, 0.36f, 0.24f);
        }
    }
}
