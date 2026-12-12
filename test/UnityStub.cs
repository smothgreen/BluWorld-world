// Minimal stand-ins for the UnityEngine types BwWorldStreamer uses, so it can be compile-checked outside Unity.
using System; using System.Collections.Generic;
namespace UnityEngine {
  public class Object { public string name; public static void Destroy(Object o) {} }
  public class Component : Object { GameObject _g; public GameObject gameObject { get { return _g ?? (_g = new GameObject("")); } set { _g = value; } } Transform _t; public Transform transform { get { return _t ?? (_t = this as Transform ?? new Transform()); } set { _t = value; } } public T GetComponent<T>() where T : Component { return null; } }
  public class Behaviour : Component {} public class MonoBehaviour : Behaviour {}
  public class Transform : Component, System.Collections.IEnumerable { public Quaternion rotation; public Vector3 forward; public System.Collections.IEnumerator GetEnumerator() { yield break; } public Vector3 position, localPosition, localScale; public void SetParent(Transform p, bool w) {}
    public Vector3 TransformPoint(Vector3 v) { return v; } public Vector3 InverseTransformPoint(Vector3 v) { return v; } public Matrix4x4 localToWorldMatrix { get { return new Matrix4x4(); } } }
  public class GameObject : Object { public Transform transform = new Transform(); public bool activeSelf = true; public int layer; public void SetActive(bool v) { activeSelf = v; } public GameObject(string n) {} public T AddComponent<T>() where T : Component, new() { return new T(); } public T GetComponent<T>() where T : Component { return null; } }
  public class Camera : Behaviour { public static Camera main; }
  public class Shader : Object { public static Shader Find(string n) { return null; } public static int PropertyToID(string n) { return 0; } public static void SetGlobalVector(int id, Vector4 v) {} }
  public class Material : Object { public Material(Shader s) {} public bool enableInstancing; public void SetFloat(string n, float v) {} public void SetVector(string n, Vector3 v) {} }
  public class Mesh : Object { public Rendering.IndexFormat indexFormat; public Vector3[] vertices; public Color32[] colors32; public int subMeshCount;
    public void SetTriangles(List<int> t, int s, bool b) {} public void SetTriangles(List<int> t, int s) {} public void SetVertices(List<Vector3> v) {} public void SetColors(List<Color32> c) {}
    public void RecalculateBounds() {} public void RecalculateNormals() {} public Bounds bounds;
    public void SetVertexBufferParams(int n, params Rendering.VertexAttributeDescriptor[] l) {} public void SetVertexBufferData<T>(T[] d, int a, int b, int c, int s, Rendering.MeshUpdateFlags f) {}
    public void SetIndexBufferParams(int n, Rendering.IndexFormat f) {} public void SetIndexBufferData<T>(T[] d, int a, int b, int c, Rendering.MeshUpdateFlags f) {}
    public void SetSubMesh(int i, Rendering.SubMeshDescriptor d, Rendering.MeshUpdateFlags f) {} public void UploadMeshData(bool b) {} }
  public struct Bounds { public Bounds(Vector3 c, Vector3 s) {} }
  public class MeshFilter : Component { public Mesh sharedMesh; }
  public class MeshRenderer : Component { public Material[] sharedMaterials; public Rendering.ShadowCastingMode shadowCastingMode; }
  public struct Vector2 { public float x, y; public Vector2(float a, float b) { x = a; y = b; } public float magnitude { get { return (float)Math.Sqrt(x * x + y * y); } } }
  public struct Vector3 { public float x, y, z; public Vector3(float a, float b, float c) { x = a; y = b; z = c; }
    public static Vector3 operator +(Vector3 a, Vector3 b) { return new Vector3(a.x + b.x, a.y + b.y, a.z + b.z); } public static Vector3 operator -(Vector3 a, Vector3 b) { return new Vector3(a.x - b.x, a.y - b.y, a.z - b.z); }
    public static Vector3 operator *(Vector3 a, float k) { return new Vector3(a.x * k, a.y * k, a.z * k); } public static Vector3 operator -(Vector3 a) { return new Vector3(-a.x, -a.y, -a.z); } }
  public struct Vector4 { public float x, y, z, w; public Vector4(float a, float b, float c, float d) { x = a; y = b; z = c; w = d; } }
  public struct Color32 { public byte r, g, b, a; public Color32(byte r, byte g, byte b, byte a) { this.r = r; this.g = g; this.b = b; this.a = a; } }
  public struct Quaternion { public static Quaternion Euler(float x, float y, float z) { return new Quaternion(); } }
  public struct Matrix4x4 { public static Matrix4x4 TRS(Vector3 p, Quaternion q, Vector3 s) { return new Matrix4x4(); } public static Matrix4x4 operator *(Matrix4x4 a, Matrix4x4 b) { return a; } }
  public static class Mathf { public const float PI = 3.14159265f; public static float Cos(float a) { return 0; } public static float Sin(float a) { return 0; } }
  public static class Debug { public static void Log(object o) {} public static void LogWarning(object o) {} public static void LogError(object o) {} }
  public static class Application { public static string streamingAssetsPath = "", temporaryCachePath = "/tmp"; }
  public static class Time { public static float realtimeSinceStartup, deltaTime; }
  public static class Graphics { public static void DrawMeshInstanced(Mesh m, int s, Material mat, Matrix4x4[] a, int n, object p, Rendering.ShadowCastingMode c, bool r) {}
    public static void DrawMeshInstanced(Mesh m, int s, Material mat, Matrix4x4[] a, int n, object p, Rendering.ShadowCastingMode c, bool r, int layer) {} }
  public class TextAsset : Object { public string text = ""; public byte[] bytes = new byte[0]; }
  public static class Resources { public static T Load<T>(string p) where T : Object { return null; } }
  public class HeaderAttribute : Attribute { public HeaderAttribute(string s) {} } public class TooltipAttribute : Attribute { public TooltipAttribute(string s) {} }
  public enum LightType { Directional, Point } public enum LightShadows { None, Hard, Soft } public enum FogMode { Linear, Exponential }
  public struct Color { public float r, g, b, a; public Color(float r, float g, float b, float a = 1) { this.r = r; this.g = g; this.b = b; this.a = a; } }
  public class Light : Behaviour { public LightType type; public Color color; public float intensity, shadowStrength; public LightShadows shadows; }
  public static class RenderSettings { public static Light sun; public static Rendering.AmbientMode ambientMode; public static Color ambientSkyColor, ambientEquatorColor, ambientGroundColor, fogColor; public static bool fog; public static FogMode fogMode; public static float fogStartDistance, fogEndDistance; public static Material skybox; }
  public class ExecuteAlways : Attribute {} public class RangeAttribute : Attribute { public RangeAttribute(float a, float b) {} }
  namespace Rendering { public enum VertexAttribute { Position, Normal, Color } public enum VertexAttributeFormat { Float32, SNorm8, UNorm8, Float16 }
    public struct VertexAttributeDescriptor { public VertexAttributeDescriptor(VertexAttribute a, VertexAttributeFormat f, int d) {} }
    [Flags] public enum MeshUpdateFlags { Default = 0, DontValidateIndices = 1, DontResetBoneBounds = 2, DontNotifyMeshUsers = 4, DontRecalculateBounds = 8 }
    public struct SubMeshDescriptor { public SubMeshDescriptor(int s, int c) { bounds = new Bounds(); firstVertex = 0; vertexCount = 0; } public Bounds bounds; public int firstVertex, vertexCount; }
    public enum IndexFormat { UInt16, UInt32 } public enum ShadowCastingMode { Off, On } public enum AmbientMode { Skybox, Trilight, Flat } }
}
