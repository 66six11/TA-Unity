using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace TA.PixelRender.Editor
{
    [InitializeOnLoad]
    public static class PixelTransparencyValidation
    {
        const string Request = "Library/PixelTransparency.validate-request";
        const string Report = "Library/PixelTransparency-validation.txt";

        static PixelTransparencyValidation() => EditorApplication.update += Poll;

        static void Poll()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || !File.Exists(Request))
                return;
            File.Delete(Request);
            Validate();
        }

        [MenuItem("Tools/TA/Pixel Render/Validate Transparency")]
        public static void Validate()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            Material opaque = null, front = null, back = null;
            RenderTexture target = null;
            Cubemap reflection = null;
            Mesh depthStep = null;
            try
            {
                var cameraObject = new GameObject("Transparency validation camera");
                cameraObject.SetActive(false);
                SceneManager.MoveGameObjectToScene(cameraObject, scene);
                var camera = cameraObject.AddComponent<Camera>();
                camera.orthographic = true;
                camera.orthographicSize = 2;
                camera.backgroundColor = Color.black;
                camera.transform.position = new Vector3(0, 0, -6);
                var pixel = cameraObject.AddComponent<PixelCamera>();
                pixel.followViewport = false;
                pixel.verticalResolution = 64;
                pixel.outlineEnabled = false;
                pixel.cameraPixelSnap = false;
                pixel.objectPixelSnap = false;

                opaque = MakeMaterial("TA/PixelRender/Toon", Color.blue);
                front = MakeMaterial("TA/PixelRender/Transparent", new Color(1, 0, 0, .5f));
                back = MakeMaterial("TA/PixelRender/Transparent", new Color(0, 1, 0, .5f));
                // Submit near geometry first to exercise back-to-front sorting.
                var nearest = Quad(scene, front, new Vector3(0, .75f, 0), new Vector2(4, 1));
                Quad(scene, back, new Vector3(0, .75f, 1), new Vector2(4, 1));
                Quad(scene, opaque, new Vector3(-1.1f, .75f, 2), new Vector2(1, 1));
                Quad(scene, opaque, new Vector3(1.1f, .75f, -1), new Vector2(1, 1));
                cameraObject.SetActive(true);

                foreach (int scale in new[] { 1, 2, 3 })
                {
                    pixel.informationScale = scale;
                    pixel.RenderNow();
                    var pixels = PixelGIDemo.Read(pixel.Output);
                    Expect(At(pixels, pixel.Output, camera, 0, .75f), new Color(.5f, .25f, 0), "transparent order");
                    Expect(At(pixels, pixel.Output, camera, -1.1f, .75f), new Color(.5f, .25f, .25f), "opaque background through glass");
                    Expect(At(pixels, pixel.Output, camera, 1.1f, .75f), Color.blue, "foreground occlusion");
                    Expect(At(pixels, pixel.Output, camera, 0, -.75f), Color.black, "pixel projection orientation");
                }

                nearest.SetActive(false);
                pixel.RenderNow();
                Expect(At(PixelGIDemo.Read(pixel.Output), pixel.Output, camera, 0, .75f),
                    new Color(0, .5f, 0), "single transparent layer");
                nearest.SetActive(true);

                pixel.luminanceStepsPerStop = 2;
                pixel.RenderNow();
                target = new RenderTexture(pixel.Output.width * 2, pixel.Output.height * 2, 24,
                    RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                target.Create();
                pixel.DisplayCamera.GetUniversalAdditionalCameraData().renderPostProcessing = false;
                RenderPipeline.SubmitRenderRequest(pixel.DisplayCamera,
                    new RenderPipeline.StandardRequest { destination = target });
                float brightness = .5f * .2126f + .25f * .7152f;
                float band = Mathf.Pow(2, Mathf.Floor(Mathf.Log(brightness, 2) * 2 + .5f) / 2);
                var screen = PixelGIDemo.Read(target);
                Expect(At(screen, target, camera, 0, .75f),
                    new Color(.5f, .25f, 0) * (band / brightness), "quantization of composited transparency");
                reflection = new Cubemap(1, TextureFormat.RGBA32, false);
                for (int face = 0; face < 6; face++)
                    reflection.SetPixels(new[] { Color.white }, (CubemapFace)face);
                reflection.Apply();
                front.SetTexture("_ReflectionCube", reflection);
                front.SetFloat("_GlassReflection", 1);
                front.SetFloat("_RefractionIOR", 1.5f);
                front.SetColor("_BaseColor", Color.clear);
                nearest.transform.position = new Vector3(0, -.75f, 0);
                pixel.RenderNow();
                Expect(At(PixelGIDemo.Read(pixel.Output), pixel.Output, camera, 0, -.75f),
                    new Color(.04f, .04f, .04f), "glass normal-incidence reflection");
                nearest.transform.rotation = Quaternion.Euler(0, 70, 0);
                pixel.RenderNow();
                float fresnel = .04f + .96f * Mathf.Pow(1 - Mathf.Cos(70 * Mathf.Deg2Rad), 5);
                Expect(At(PixelGIDemo.Read(pixel.Output), pixel.Output, camera, 0, -.75f),
                    new Color(fresnel, fresnel, fresnel), "glass grazing reflection");
                front.SetFloat("_GlassReflection", 0);
                front.SetFloat("_RefractionPixels", 16);
                front.SetFloat("_RefractionIOR", 1.45f);
                Quad(scene, opaque, new Vector3(.6f, -.75f, 2), new Vector2(.8f, 1));
                pixel.RenderNow();
                Expect(At(PixelGIDemo.Read(pixel.Output), pixel.Output, camera, 0, -.75f),
                    Color.blue, "glass refraction samples displaced background");
                nearest.transform.rotation = Quaternion.identity;
                nearest.transform.localScale = new Vector3(1, 1, 1);
                front.SetFloat("_RefractionPixels", 0);
                front.SetFloat("_EdgeRefractionPixels", 3);
                var edgeBackground = Quad(scene, opaque, new Vector3(-.65f, -.75f, 2), new Vector2(.18f, 1));
                pixel.RenderNow();
                Expect(At(PixelGIDemo.Read(pixel.Output), pixel.Output, camera, -.47f, -.75f),
                    Color.blue, "glass edge brightens over black");
                edgeBackground.transform.position = new Vector3(-.46f, -.75f, 2);
                pixel.RenderNow();
                Expect(At(PixelGIDemo.Read(pixel.Output), pixel.Output, camera, -.47f, -.75f),
                    Color.black, "glass edge darkens over blue");
                edgeBackground.SetActive(false);
                pixel.RenderNow();
                Expect(At(PixelGIDemo.Read(pixel.Output), pixel.Output, camera, -.47f, -.75f),
                    Color.black, "glass edge disappears over uniform black");
                var quadMesh = nearest.GetComponent<MeshFilter>().sharedMesh;
                depthStep = new Mesh();
                depthStep.CombineMeshes(new[]
                {
                    new CombineInstance { mesh = quadMesh, transform = Matrix4x4.Translate(new Vector3(-.5f, -.75f, 0)) },
                    new CombineInstance { mesh = quadMesh, transform = Matrix4x4.Translate(new Vector3(.5f, -.75f, 1)) }
                });
                var stepObject = new GameObject("Same mesh glass depth step");
                SceneManager.MoveGameObjectToScene(stepObject, scene);
                stepObject.layer = 29;
                stepObject.AddComponent<MeshFilter>().sharedMesh = depthStep;
                stepObject.AddComponent<MeshRenderer>().sharedMaterial = front;
                nearest.SetActive(false);
                front.SetFloat("_GlassReflection", 1);
                front.SetFloat("_EdgeRefractionPixels", 0);
                front.SetFloat("_EdgeReflection", 1);
                pixel.RenderNow();
                var depthPixels = PixelGIDemo.Read(pixel.Output);
                Expect(At(depthPixels, pixel.Output, camera, -.03f, -.75f), Color.white, "near side of same-mesh depth step");
                float f0 = Mathf.Pow((1.45f - 1) / (1.45f + 1), 2);
                Expect(At(depthPixels, pixel.Output, camera, .03f, -.75f),
                    new Color(f0, f0, f0), "far side of same-mesh depth step");
                front.SetFloat("_EdgeDepthThreshold", 2);
                pixel.RenderNow();
                Expect(At(PixelGIDemo.Read(pixel.Output), pixel.Output, camera, -.03f, -.75f),
                    new Color(f0, f0, f0), "depth step below configured threshold");
                stepObject.SetActive(false);
                nearest.SetActive(true);
                front.SetFloat("_EdgeDepthThreshold", .12f);
                var contact = Quad(scene, opaque, new Vector3(.5f, -.75f, -.05f), new Vector2(1, 1));
                pixel.RenderNow();
                var contactPixels = PixelGIDemo.Read(pixel.Output);
                Expect(At(contactPixels, pixel.Output, camera, -.03f, -.75f), Color.white, "glass contact edge");
                Expect(At(contactPixels, pixel.Output, camera, .03f, -.75f), Color.blue, "opaque side stays opaque");
                contact.transform.position = new Vector3(.5f, -.75f, -1);
                pixel.RenderNow();
                Expect(At(PixelGIDemo.Read(pixel.Output), pixel.Output, camera, -.03f, -.75f),
                    new Color(f0, f0, f0), "distant foreground is not glass contact");
                contact.SetActive(false);
                front.SetFloat("_EdgeReflection", 0);
                var blurTarget = Quad(scene, opaque, new Vector3(.22f, -.75f, 2), new Vector2(.12f, .5f));
                front.SetFloat("_GlassReflection", 0);
                front.SetFloat("_Roughness", .375f);
                pixel.RenderNow();
                Expect(At(PixelGIDemo.Read(pixel.Output), pixel.Output, camera, 0, -.75f),
                    new Color(0, 0, .125f), "rough glass blurs the transmitted image");
                front.SetFloat("_Roughness", 0);
                pixel.RenderNow();
                Expect(At(PixelGIDemo.Read(pixel.Output), pixel.Output, camera, 0, -.75f),
                    Color.black, "smooth glass preserves transmission detail");
                blurTarget.SetActive(false);
                cameraObject.AddComponent<PixelToonLighting>();
                front.SetFloat("_GlassReflection", 1);
                front.SetFloat("_Roughness", .5f);
                pixel.RenderNow();
                Color indirectOnly = At(PixelGIDemo.Read(pixel.Output), pixel.Output, camera, 0, -.75f);
                var lightObject = new GameObject("Glass specular validation light");
                SceneManager.MoveGameObjectToScene(lightObject, scene);
                var light = lightObject.AddComponent<Light>();
                light.type = LightType.Directional;
                light.intensity = 1;
                light.cullingMask = 1 << 29;
                pixel.RenderNow();
                Color directlyLit = At(PixelGIDemo.Read(pixel.Output), pixel.Output, camera, 0, -.75f);
                if (directlyLit.r - indirectOnly.r < .02f)
                    throw new InvalidOperationException($"Missing direct glass highlight: {indirectOnly} to {directlyLit}");
                File.WriteAllText(Report,
                    "PASS: alpha, transparent ordering, opaque occlusion and orientation at information scales 1, 2 and 3.\n"
                    + "PASS: screen output quantizes composited transparency after alpha blending.\n"
                    + "PASS: glass reflects at zero tint opacity and brightens at grazing angles.\n"
                    + "PASS: tilted glass samples a displaced opaque background pixel.\n"
                    + "PASS: glass edge brightens, darkens, or disappears based on its background.\n"
                    + "PASS: glass detects a same-mesh depth step on the near side and respects the threshold.\n"
                    + "PASS: opaque contact outlines visible glass and rejects distant occluders.\n"
                    + "PASS: roughness blurs transmitted background at zero tint opacity.\n"
                    + "PASS: direct lighting adds a GGX highlight to clear glass.\n");
            }
            catch (Exception error)
            {
                File.WriteAllText(Report, error.ToString());
                Debug.LogException(error);
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                if (target)
                {
                    if (RenderTexture.active == target) RenderTexture.active = null;
                    target.Release();
                    UnityEngine.Object.DestroyImmediate(target);
                }
                UnityEngine.Object.DestroyImmediate(opaque);
                UnityEngine.Object.DestroyImmediate(front);
                UnityEngine.Object.DestroyImmediate(reflection);
                UnityEngine.Object.DestroyImmediate(depthStep);
                UnityEngine.Object.DestroyImmediate(back);
            }
        }

        static Material MakeMaterial(string name, Color color)
        {
            var shader = Shader.Find(name);
            if (!shader) throw new InvalidOperationException("Missing shader " + name);
            var material = new Material(shader);
            material.SetColor("_BaseColor", color);
            return material;
        }

        static GameObject Quad(Scene scene, Material material, Vector3 position, Vector2 size)
        {
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            SceneManager.MoveGameObjectToScene(quad, scene);
            quad.layer = 29;
            quad.transform.position = position;
            quad.transform.localScale = new Vector3(size.x, size.y, 1);
            quad.GetComponent<Renderer>().sharedMaterial = material;
            return quad;
        }

        static Color At(Color[] pixels, RenderTexture texture, Camera camera, float x, float y)
        {
            var uv = camera.WorldToViewportPoint(new Vector3(x, y, 0));
            return pixels[Mathf.FloorToInt(uv.y * texture.height) * texture.width +
                Mathf.FloorToInt(uv.x * texture.width)];
        }

        static void Expect(Color actual, Color expected, string label)
        {
            if (Mathf.Abs(actual.r - expected.r) > .015f ||
                Mathf.Abs(actual.g - expected.g) > .015f || Mathf.Abs(actual.b - expected.b) > .015f)
                throw new InvalidOperationException($"{label}: expected {expected}, got {actual}");
        }
    }
}
