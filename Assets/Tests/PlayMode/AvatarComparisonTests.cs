using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using UniVRM10;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // 받아 둔 후보 아바타를 모두 UniVRM으로 불러와 체형과 시각 항목을 재고 비교표를 만든다(#6, ADR-0002).
    // 결과: Logs/avatar-compare/comparison.md(표), Logs/avatar-compare/lineup.png(고정 카메라 렌더).
    // 표는 Docs/Avatars/comparison.md에 옮겨 적는다. 아바타는 `python3 Tools/fetch_avatars.py`로 받는다.
    public sealed class AvatarComparisonTests
    {
        const string DownloadDir = "Assets/Avatars/Downloaded";
        const string OutputDir = "Logs/avatar-compare";
        const int SettleFrames = 30;
        const string MToon10Shader = "VRM10/Universal Render Pipeline/MToon10";

        // 스프링 본 관절 이름이나 스프링 이름에 이것이 있으면 머리카락으로 센다. 나머지는 옷과 장식이다.
        static readonly Regex HairName = new Regex(@"hair|bang|ahoge|ponytail|twintail|髪|kami", RegexOptions.IgnoreCase);

        static readonly HumanBodyBones[] RequiredBones =
        {
            HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Neck, HumanBodyBones.Head,
            HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, HumanBodyBones.RightHand,
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot,
        };

        sealed class Row
        {
            public string File;
            public string SourceVersion;
            public float Height, Arm, Leg, Head;
            public int TextureCount, MaxTexture;
            public int Springs, HairJoints, OtherJoints;
            public int PresetExpressions, CustomExpressions;
            public int Materials, MToonMaterials;
            public string OtherShaders;
            public bool ShadersSupported;
        }

        [UnityTest]
        public IEnumerator Candidates_LoadAsVrm10_AndProduceComparisonTable()
        {
            var dir = Path.GetFullPath(DownloadDir);
            var files = Directory.Exists(dir)
                ? Directory.GetFiles(dir, "*.vrm").OrderBy(f => f, StringComparer.Ordinal).ToArray()
                : Array.Empty<string>();
            if (files.Length < 2)
                Assert.Ignore("need at least two avatars: run `python3 Tools/fetch_avatars.py`");

            var rows = new List<Row>();
            var loaded = new List<Vrm10Instance>();
            foreach (var path in files)
            {
                var version = ReadSourceVersion(path);
                // VRM 0.x 파일은 UniVRM이 불러오면서 1.0으로 바꾼다. 실패하면 여기서 드러난다.
                Task<Vrm10Instance> load = Vrm10.LoadPathAsync(path, canLoadVrm0X: true);
                while (!load.IsCompleted) yield return null;
                Assert.That(load.IsFaulted, Is.False, $"{Path.GetFileName(path)}: {load.Exception}");
                var vrm = load.Result;
                Assert.That(vrm, Is.Not.Null, $"{Path.GetFileName(path)}: LoadPathAsync returned null");
                loaded.Add(vrm);

                // 스프링 본과 표정 런타임이 돌아도 에러가 없는지 본다(에러 로그가 나면 테스트가 실패한다).
                for (var i = 0; i < SettleFrames; i++) yield return null;

                var row = Measure(vrm, Path.GetFileName(path), version);
                Assert.That(row.ShadersSupported, Is.True, $"{row.File}: unsupported or error shader");
                rows.Add(row);
            }

            Directory.CreateDirectory(OutputDir);
            var table = BuildTable(rows);
            File.WriteAllText(Path.Combine(OutputDir, "comparison.md"), table);
            Debug.Log("[AvatarCompare]\n" + table);

            yield return RenderLineup(loaded, rows, Path.Combine(OutputDir, "lineup.png"));

            foreach (var vrm in loaded) Object.Destroy(vrm.gameObject);
        }

        static Row Measure(Vrm10Instance vrm, string file, string version)
        {
            var animator = vrm.GetComponent<Animator>();
            Assert.That(animator != null && animator.avatar != null && animator.avatar.isValid && animator.avatar.isHuman,
                Is.True, $"{file}: not a valid humanoid");
            foreach (var bone in RequiredBones)
                Assert.That(animator.GetBoneTransform(bone), Is.Not.Null, $"{file}: missing bone {bone}");
            Vector3 P(HumanBodyBones b) => animator.GetBoneTransform(b).position;

            var (minY, maxY) = MeshVerticalExtent(vrm.gameObject);
            var height = maxY - minY;
            var arm = Vector3.Distance(P(HumanBodyBones.LeftUpperArm), P(HumanBodyBones.LeftLowerArm))
                      + Vector3.Distance(P(HumanBodyBones.LeftLowerArm), P(HumanBodyBones.LeftHand));
            var leg = Vector3.Distance(P(HumanBodyBones.LeftUpperLeg), P(HumanBodyBones.LeftLowerLeg))
                      + Vector3.Distance(P(HumanBodyBones.LeftLowerLeg), P(HumanBodyBones.LeftFoot))
                      + (P(HumanBodyBones.LeftFoot).y - minY);
            var head = maxY - P(HumanBodyBones.Neck).y;

            var row = new Row
            {
                File = Path.GetFileNameWithoutExtension(file),
                SourceVersion = version,
                Height = height, Arm = arm, Leg = leg, Head = head,
            };

            var materials = vrm.GetComponentsInChildren<Renderer>(true)
                .SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct().ToList();
            var textures = new HashSet<Texture>();
            foreach (var m in materials)
            foreach (var id in m.GetTexturePropertyNameIDs())
            {
                var t = m.GetTexture(id);
                if (t != null) textures.Add(t);
            }
            row.TextureCount = textures.Count;
            row.MaxTexture = textures.Count == 0 ? 0 : textures.Max(t => Mathf.Max(t.width, t.height));

            row.Materials = materials.Count;
            row.MToonMaterials = materials.Count(m => m.shader.name == MToon10Shader);
            row.OtherShaders = string.Join(", ", materials.Select(m => m.shader.name)
                .Where(n => n != MToon10Shader).Distinct().OrderBy(n => n, StringComparer.Ordinal));
            row.ShadersSupported = materials.All(m =>
                m.shader.isSupported && m.shader.name != "Hidden/InternalErrorShader");

            foreach (var spring in vrm.SpringBone.Springs)
            {
                row.Springs++;
                foreach (var joint in spring.Joints.Where(j => j != null))
                {
                    if (HairName.IsMatch(joint.name) || HairName.IsMatch(spring.Name ?? "")) row.HairJoints++;
                    else row.OtherJoints++;
                }
            }

            foreach (var (preset, clip) in vrm.Vrm.Expression.Clips)
            {
                var bound = clip.MorphTargetBindings.Length + clip.MaterialColorBindings.Length
                            + clip.MaterialUVBindings.Length + clip.NodeTransformBindings.Length > 0;
                if (!bound) continue;
                if (preset == ExpressionPreset.custom) row.CustomExpressions++;
                else row.PresetExpressions++;
            }
            return row;
        }

        // 스키닝을 적용한 정점으로 메쉬 전체의 세로 범위를 잰다. 렌더러 bounds보다 정확하다.
        static (float min, float max) MeshVerticalExtent(GameObject root)
        {
            float min = float.PositiveInfinity, max = float.NegativeInfinity;
            var baked = new Mesh();
            foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (smr.sharedMesh == null) continue;
                smr.BakeMesh(baked, true);
                foreach (var v in baked.vertices)
                {
                    var y = smr.transform.TransformPoint(v).y;
                    min = Mathf.Min(min, y); max = Mathf.Max(max, y);
                }
            }
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>())
            {
                if (mf.sharedMesh == null) continue;
                foreach (var v in mf.sharedMesh.vertices)
                {
                    var y = mf.transform.TransformPoint(v).y;
                    min = Mathf.Min(min, y); max = Mathf.Max(max, y);
                }
            }
            Object.Destroy(baked);
            return (min, max);
        }

        // GLB의 JSON 청크에서 확장 이름으로 원본 VRM 버전을 읽는다.
        static string ReadSourceVersion(string path)
        {
            using var reader = new BinaryReader(File.OpenRead(path));
            reader.ReadBytes(12);
            var length = reader.ReadInt32();
            reader.ReadInt32();
            var json = Encoding.UTF8.GetString(reader.ReadBytes(length));
            if (json.Contains("\"VRMC_vrm\"")) return "1.0";
            if (json.Contains("\"VRM\"")) return "0.x";
            return "?";
        }

        static string BuildTable(List<Row> rows)
        {
            string F(float v) => v.ToString("0.000", CultureInfo.InvariantCulture);
            string R(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);
            var sb = new StringBuilder();
            sb.AppendLine("| 아바타 | 원본 VRM | 키(m) | 팔/키 | 다리/키 | 목 위/키 | 등신 | 텍스처 수 | 최대 텍스처(px) | 스프링 수 | 머리카락 관절 | 그 밖 관절 | 표정(프리셋+커스텀) | MToon10 재질 | 그 밖 셰이더 |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach (var r in rows)
            {
                sb.AppendLine($"| {r.File} | {r.SourceVersion} | {F(r.Height)} | {R(r.Arm / r.Height)} | {R(r.Leg / r.Height)} " +
                              $"| {R(r.Head / r.Height)} | {(r.Height / r.Head).ToString("0.0", CultureInfo.InvariantCulture)} " +
                              $"| {r.TextureCount} | {r.MaxTexture} | {r.Springs} | {r.HairJoints} | {r.OtherJoints} " +
                              $"| {r.PresetExpressions}+{r.CustomExpressions} | {r.MToonMaterials}/{r.Materials} " +
                              $"| {(string.IsNullOrEmpty(r.OtherShaders) ? "-" : r.OtherShaders)} |");
            }
            return sb.ToString();
        }

        // 후보를 키 순서로 나란히 세우고 고정 정사영 카메라로 렌더링해 PNG로 저장한다.
        static float HandSpan(Vrm10Instance vrm)
        {
            var animator = vrm.GetComponent<Animator>();
            var l = animator.GetBoneTransform(HumanBodyBones.LeftHand).position;
            var r = animator.GetBoneTransform(HumanBodyBones.RightHand).position;
            return Mathf.Abs(l.x - r.x) + 0.2f;
        }

        static IEnumerator RenderLineup(List<Vrm10Instance> avatars, List<Row> rows, string pngPath)
        {
            const int width = 1280, height = 720;
            const float gap = 0.1f;
            // 키 큰 순서로 +X에서 -X로 세운다. 카메라가 -Z를 보므로 화면 왼쪽부터 키 큰 순이 된다.
            var order = Enumerable.Range(0, avatars.Count).OrderByDescending(i => rows[i].Height).ToList();
            var spans = avatars.Select(HandSpan).ToList();
            var x = 0f;
            var xs = new float[avatars.Count];
            for (var k = 0; k < order.Count; k++)
            {
                if (k > 0) x -= (spans[order[k - 1]] + spans[order[k]]) * 0.5f + gap;
                xs[order[k]] = x;
            }
            var center = (xs.Max() + xs.Min()) * 0.5f;
            var total = xs.Max() - xs.Min() + (spans[order[0]] + spans[order[order.Count - 1]]) * 0.5f;
            for (var i = 0; i < avatars.Count; i++)
                avatars[i].transform.position = new Vector3(xs[i] - center, 0, 0);
            for (var i = 0; i < SettleFrames; i++) yield return null;

            var tallest = rows.Max(r => r.Height);
            var lightGo = new GameObject("LineupLight");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.transform.rotation = Quaternion.Euler(30, 160, 0);

            var camGo = new GameObject("LineupCamera");
            var cam = camGo.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = Mathf.Max(tallest * 0.6f, total * height / width * 0.56f);
            cam.transform.position = new Vector3(0, tallest * 0.5f, 5);
            cam.transform.rotation = Quaternion.Euler(0, 180, 0);
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.55f, 0.57f, 0.6f);

            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            cam.targetTexture = rt;
            cam.Render();
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            File.WriteAllBytes(pngPath, tex.EncodeToPNG());
            Debug.Log("[AvatarCompare] lineup left to right: " +
                      string.Join(", ", order.Select(i => rows[i].File)) + $" -> {pngPath}");

            cam.targetTexture = null;
            Object.Destroy(tex); Object.Destroy(rt); Object.Destroy(camGo); Object.Destroy(lightGo);
        }
    }
}
