// Minimal stand-ins for the UnityEngine types BwWorldStreamer uses, so it can be compile-checked outside Unity.
using System; using System.Collections.Generic;
namespace UnityEngine {
  public class Object { public string name; public static void Destroy(Object o) {} }
  public class Component : Object { GameObject _g; public GameObject gameObject { get { return _g ?? (_g = new GameObject("")); } set { _g = value; } } Transform _t; public Transform transform { get { return _t ?? (_t = this as Transform ?? new Transform()); } set { _t = value; } } public T GetComponent<T>() where T : Component { return null; } }
  public class Behaviour : Component {} public class MonoBehaviour : Behaviour {}
  public class Transform : Component { public Vector3 position, localPosition, localScale; public void SetParent(Transform p, bool w) {}
    public Vector3 TransformPoint(Vector3 v) { return v; } public Vector3 InverseTransformPoint(Vector3 v) { return v; } public Matrix4x4 localToWorldMatrix { get { return new Matrix4x4(); } } }
  public class GameObject : Object { public Transform transform = new Transform(); public bool activeSelf = true; public int layer; public void SetActive(bool v) { activeSelf = v; } public GameObject(string n) {} public T AddComponent<T>() where T : Component, new() { return new T(); } public T GetComponent<T>() where T : Component { return null; } }
  public class Camera : Behaviour { public static Camera main; }
  public class Shader : Object { public static Shader Find(string n) { return null; } }
  public class Material : Object { public Material(Shader s) {} public bool enableInstancing; public void SetFloat(string n, float v) {} }
  public class Mesh : Object { public Rendering.IndexFormat indexFormat; public Vector3[] vertices; public Color32[] colors32; public int subMeshCount;
    public void SetTriangles(List<int> t, int s, bool b) {} public void SetTriangles(List<int> t, int s) {} public void SetVertices(List<Vector3> v) {} public void SetColors(List<Color32> c) {}
    public void RecalculateBounds() {} public void RecalculateNormals() {} }
  public class MeshFilter : Component { public Mesh sharedMesh; }
  public class MeshRenderer : Component { public Material[] sharedMaterials; public Rendering.ShadowCastingMode shadowCastingMode; }
  public struct Vector2 { public float x, y; public Vector2(float a, float b) { x = a; y = b; } public float magnitude { get { return (float)Math.Sqrt(x * x + y * y); } } }
  public struct Vector3 { public float x, y, z; public Vector3(float a, float b, float c) { x = a; y = b; z = c; }
    public static Vector3 operator +(Vector3 a, Vector3 b) { return new Vector3(a.x + b.x, a.y + b.y, a.z + b.z); } public static Vector3 operator -(Vector3 a, Vector3 b) { return new Vector3(a.x - b.x, a.y - b.y, a.z - b.z); }
    public static Vector3 operator *(Vector3 a, float k) { return new Vector3(a.x * k, a.y * k, a.z * k); } }
  public struct Vector4 { public float x, y, z, w; }
  public struct Color32 { public Color32(byte r, byte g, byte b, byte a) {} }
  public struct Quaternion { public static Quaternion Euler(float x, float y, float z) { return new Quaternion(); } }
  public struct Matrix4x4 { public static Matrix4x4 TRS(Vector3 p, Quaternion q, Vector3 s) { return new Matrix4x4(); } public static Matrix4x4 operator *(Matrix4x4 a, Matrix4x4 b) { return a; } }
  public static class Mathf { public const float PI = 3.14159265f; public static float Cos(float a) { return 0; } public static float Sin(float a) { return 0; } }
  public static class Debug { public static void Log(object o) {} public static void LogWarning(object o) {} public static void LogError(object o) {} }
  public static class Application { public static string streamingAssetsPath = "", temporaryCachePath = "/tmp"; }
  public static class Time { public static float realtimeSinceStartup, deltaTime; }
  public static class Graphics { public static void DrawMeshInstanced(Mesh m, int s, Material mat, Matrix4x4[] a, int n, object p, Rendering.ShadowCastingMode c, bool r) {}
    public static void DrawMeshInstanced(Mesh m, int s, Material mat, Matrix4x4[] a, int n, object p, Rendering.ShadowCastingMode c, bool r, int layer) {} }
  public class TextAsset : Object { public string text = ""; }
  public class HeaderAttribute : Attribute { public HeaderAttribute(string s) {} } public class TooltipAttribute : Attribute { public TooltipAttribute(string s) {} }
  namespace Rendering { public enum IndexFormat { UInt16, UInt32 } public enum ShadowCastingMode { Off, On } }
}
