// Just enough of UnityEngine to compile and run test cases. Behaviour follows Unity where a test can see it;
// everything else is left out so that using it is a compile error and not a silent wrong answer.
using System;
using System.Collections.Generic;
using System.Linq;

namespace UnityEngine
{
    [AttributeUsage(AttributeTargets.Field)] public sealed class SerializeField : Attribute { }
    [AttributeUsage(AttributeTargets.Field)] public sealed class HideInInspector : Attribute { }
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class AddComponentMenu : Attribute { public AddComponentMenu(string menuName) { } }

    public class Object
    {
        public string name { get; set; } = string.Empty;

        /// <summary>Unity destroys at the end of the frame, so the call is only recorded.</summary>
        public static void Destroy(Object obj) => Debug.Log("[Destroy] " + (obj == null ? "null" : obj.name));

        public static bool operator ==(Object x, Object y) => ReferenceEquals(x, y);
        public static bool operator !=(Object x, Object y) => !ReferenceEquals(x, y);
        public static implicit operator bool(Object exists) => !ReferenceEquals(exists, null);
        public override bool Equals(object other) => ReferenceEquals(this, other);
        public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
        public override string ToString() => name + " (" + GetType().Name + ")";
    }

    public class Component : Object
    {
        private GameObject _gameObject;

        public GameObject gameObject => _gameObject;
        public Transform transform => _gameObject.transform;

        public T GetComponent<T>() => _gameObject.GetComponent<T>();
        public Component GetComponent(Type type) => _gameObject.GetComponent(type);
        public Component[] GetComponents(Type type) => _gameObject.GetComponents(type);
        public T[] GetComponents<T>() => _gameObject.GetComponents<T>();
        public T GetComponentInChildren<T>() => _gameObject.GetComponentInChildren<T>();
        public T GetComponentInChildren<T>(bool includeInactive) => _gameObject.GetComponentInChildren<T>(includeInactive);
        public Component GetComponentInChildren(Type type) => _gameObject.GetComponentInChildren(type);
        public Component GetComponentInChildren(Type type, bool includeInactive) => _gameObject.GetComponentInChildren(type, includeInactive);
        public T GetComponentInParent<T>() => _gameObject.GetComponentInParent<T>();
        public T GetComponentInParent<T>(bool includeInactive) => _gameObject.GetComponentInParent<T>(includeInactive);
        public Component GetComponentInParent(Type type) => _gameObject.GetComponentInParent(type);
        public Component GetComponentInParent(Type type, bool includeInactive) => _gameObject.GetComponentInParent(type, includeInactive);
        public T[] GetComponentsInChildren<T>() => _gameObject.GetComponentsInChildren<T>();
        public T[] GetComponentsInChildren<T>(bool includeInactive) => _gameObject.GetComponentsInChildren<T>(includeInactive);

        /// <summary>Not in <c>ExternRegistry</c>, so using it has to be a compile error.</summary>
        public void GetComponentsInChildren<T>(bool includeInactive, List<T> results) => results.AddRange(GetComponentsInChildren<T>(includeInactive));

        public Component[] GetComponentsInChildren(Type type) => _gameObject.GetComponentsInChildren(type);
        public Component[] GetComponentsInChildren(Type type, bool includeInactive) => _gameObject.GetComponentsInChildren(type, includeInactive);
        public T[] GetComponentsInParent<T>() => _gameObject.GetComponentsInParent<T>();
        public T[] GetComponentsInParent<T>(bool includeInactive) => _gameObject.GetComponentsInParent<T>(includeInactive);
        public Component[] GetComponentsInParent(Type type) => _gameObject.GetComponentsInParent(type);
        public Component[] GetComponentsInParent(Type type, bool includeInactive) => _gameObject.GetComponentsInParent(type, includeInactive);

        internal virtual void ActiveChanged(bool active) { }

        internal void Attach(GameObject owner)
        {
            _gameObject = owner;
            name = owner.name;
        }
    }

    public class Behaviour : Component { public bool enabled { get; set; } = true; }

    public class Collider : Component { }
    public class Collision { }
    public class Joint2D : Behaviour { }

    public class Transform : Component, System.Collections.IEnumerable
    {
        public System.Collections.IEnumerator GetEnumerator() { for (int i = 0; i < childCount; i++) yield return GetChild(i); }

        private readonly List<Transform> _children = new List<Transform>();

        public Transform parent { get; private set; }
        public int childCount => _children.Count;
        public Vector3 localPosition { get; set; }
        public Transform GetChild(int index) => _children[index];

        public void SetParent(Transform newParent)
        {
            parent?._children.Remove(this);
            parent = newParent;
            newParent?._children.Add(this);
        }
    }

    public sealed class GameObject : Object
    {
        private readonly List<Component> _components = new List<Component>();

        public GameObject(string name)
        {
            this.name = name;
            transform = new Transform();
            Add(transform);
        }

        public Transform transform { get; }
        public bool activeSelf { get; private set; } = true;
        public bool activeInHierarchy => activeSelf && (transform.parent == null || transform.parent.gameObject.activeInHierarchy);

        /// <summary>Only the components of the object itself are told, not those of its children.</summary>
        public void SetActive(bool value)
        {
            if (activeSelf == value)
                return;

            activeSelf = value;
            _components.ToList().ForEach(component => component.ActiveChanged(value));
        }

        public T GetComponent<T>() => _components.OfType<T>().FirstOrDefault();
        public Component GetComponent(Type type) => _components.FirstOrDefault(type.IsInstanceOfType);
        public Component[] GetComponents(Type type) => _components.Where(type.IsInstanceOfType).ToArray();

        public T[] GetComponents<T>() => _components.OfType<T>().ToArray();

        // Unity skips inactive objects without includeInactive, but GetComponentInChildren always looks at the object itself.
        public T GetComponentInChildren<T>() => GetComponentInChildren<T>(false);
        public T GetComponentInChildren<T>(bool includeInactive) => GetComponents<T>().Concat(GetComponentsInChildren<T>(includeInactive)).FirstOrDefault();
        public Component GetComponentInChildren(Type type) => GetComponentInChildren(type, false);
        public Component GetComponentInChildren(Type type, bool includeInactive) => GetComponents(type).Concat(GetComponentsInChildren(type, includeInactive)).FirstOrDefault();
        public T GetComponentInParent<T>() => GetComponentInParent<T>(false);
        public T GetComponentInParent<T>(bool includeInactive) => GetComponentsInParent<T>(includeInactive).FirstOrDefault();
        public Component GetComponentInParent(Type type) => GetComponentInParent(type, false);
        public Component GetComponentInParent(Type type, bool includeInactive) => GetComponentsInParent(type, includeInactive).FirstOrDefault();
        public T[] GetComponentsInChildren<T>() => GetComponentsInChildren<T>(false);
        public T[] GetComponentsInChildren<T>(bool includeInactive) => Descendants(includeInactive).SelectMany(o => o.GetComponents<T>()).ToArray();
        public Component[] GetComponentsInChildren(Type type) => GetComponentsInChildren(type, false);
        public Component[] GetComponentsInChildren(Type type, bool includeInactive) => Descendants(includeInactive).SelectMany(o => o.GetComponents(type)).ToArray();
        public T[] GetComponentsInParent<T>() => GetComponentsInParent<T>(false);
        public T[] GetComponentsInParent<T>(bool includeInactive) => Ancestors(includeInactive).SelectMany(o => o.GetComponents<T>()).ToArray();
        public Component[] GetComponentsInParent(Type type) => GetComponentsInParent(type, false);
        public Component[] GetComponentsInParent(Type type, bool includeInactive) => Ancestors(includeInactive).SelectMany(o => o.GetComponents(type)).ToArray();

        private IEnumerable<GameObject> Descendants(bool includeInactive)
        {
            if (!includeInactive && !activeInHierarchy)
                return new GameObject[0];

            IEnumerable<Transform> children = Enumerable.Range(0, transform.childCount).Select(transform.GetChild);
            return new[] { this }.Concat(children.SelectMany(child => child.gameObject.Descendants(includeInactive)));
        }

        private IEnumerable<GameObject> Ancestors(bool includeInactive)
        {
            for (Transform current = transform; current != null; current = current.parent)
            {
                if (includeInactive || current.gameObject.activeInHierarchy)
                    yield return current.gameObject;
            }
        }

        internal void Add(Component component)
        {
            component.Attach(this);
            _components.Add(component);
        }
    }

    public class Mesh : Object
    {
        public void SetVertices(List<Vector3> inVertices) => SetVertices(inVertices.ToArray());
        public void SetVertices(Vector3[] inVertices) => Debug.Log("[Mesh] vertices " + string.Join(" ", inVertices));
        public void SetTriangles(List<int> triangles, int submesh) => SetTriangles(triangles.ToArray(), submesh);
        public void SetTriangles(int[] triangles, int submesh) => Debug.Log("[Mesh] triangles " + string.Join(" ", triangles) + " in " + submesh);
        public void SetUVs(int channel, List<Vector2> uvs) => SetUVs(channel, uvs.ToArray());
        public void SetUVs(int channel, Vector2[] uvs) => Debug.Log("[Mesh] uvs " + string.Join(" ", uvs) + " in " + channel);

        /// <summary>Not in <c>ExternRegistry</c>, so using it has to be a compile error.</summary>
        public void GetVertices(List<Vector3> vertices) => vertices.Clear();
    }

    /// <summary>Everything a test logs is what gets compared between C# and Udon.</summary>
    public static class Debug
    {
        public static void Log(object message) => BetterUdon.Testing.TestLog.Write(message);
        public static void LogWarning(object message) => BetterUdon.Testing.TestLog.Write("[Warning] " + message);
        public static void LogError(object message) => BetterUdon.Testing.TestLog.Write("[Error] " + message);
    }

    public static class Application { public static string dataPath = string.Empty; }

    public struct Vector2
    {
        public float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
        public float magnitude => (float)Math.Sqrt(x * x + y * y);
        public Vector2 normalized => new Vector2(x / magnitude, y / magnitude);
        public void Set(float newX, float newY) { x = newX; y = newY; }
        public void Normalize() => this = normalized;
        public void Scale(Vector2 scale) => this = Scale(this, scale);
        public static Vector2 Scale(Vector2 a, Vector2 b) => new Vector2(a.x * b.x, a.y * b.y);
        public static Vector2 operator +(Vector2 a, Vector2 b) => new Vector2(a.x + b.x, a.y + b.y);
        public static Vector2 operator -(Vector2 a, Vector2 b) => new Vector2(a.x - b.x, a.y - b.y);
        public static implicit operator Vector2(Vector3 v) => new Vector2(v.x, v.y);
        public static implicit operator Vector3(Vector2 v) => new Vector3(v.x, v.y, 0);
        public override string ToString() => $"({x:F2}, {y:F2})";
    }

    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public float this[int index]
        {
            get => index == 0 ? x : index == 1 ? y : z;
            set { if (index == 0) x = value; else if (index == 1) y = value; else z = value; }
        }
        public static Vector3 zero => default;
        public static Vector3 one => new Vector3(1, 1, 1);
        public float magnitude => (float)Math.Sqrt(x * x + y * y + z * z);
        public void Set(float newX, float newY, float newZ) { x = newX; y = newY; z = newZ; }
        public Vector3 normalized => new Vector3(x / magnitude, y / magnitude, z / magnitude);
        public void Normalize() => this = normalized;
        public void Scale(Vector3 scale) => this = Scale(this, scale);
        public static Vector3 Scale(Vector3 a, Vector3 b) => new Vector3(a.x * b.x, a.y * b.y, a.z * b.z);
        public static Vector3 Min(Vector3 a, Vector3 b) => new Vector3(Math.Min(a.x, b.x), Math.Min(a.y, b.y), Math.Min(a.z, b.z));
        public static Vector3 Max(Vector3 a, Vector3 b) => new Vector3(Math.Max(a.x, b.x), Math.Max(a.y, b.y), Math.Max(a.z, b.z));
        public static float Dot(Vector3 lhs, Vector3 rhs) => lhs.x * rhs.x + lhs.y * rhs.y + lhs.z * rhs.z;
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 operator *(Vector3 a, float d) => new Vector3(a.x * d, a.y * d, a.z * d);
        public static bool operator ==(Vector3 a, Vector3 b) => a.x == b.x && a.y == b.y && a.z == b.z;
        public static bool operator !=(Vector3 a, Vector3 b) => !(a == b);
        public override bool Equals(object other) => other is Vector3 v && this == v;
        public override int GetHashCode() => (x, y, z).GetHashCode();
        public override string ToString() => $"({x:F2}, {y:F2}, {z:F2})";
    }

    public struct Vector4
    {
        public float x, y, z, w;
        public Vector4(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
    }

    public struct Quaternion
    {
        public float x, y, z, w;
        public Quaternion(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
        public Quaternion normalized
        {
            get
            {
                float length = (float)Math.Sqrt(x * x + y * y + z * z + w * w);
                return new Quaternion(x / length, y / length, z / length, w / length);
            }
        }
        public void Set(float newX, float newY, float newZ, float newW) => this = new Quaternion(newX, newY, newZ, newW);
        public void Normalize() => this = normalized;
    }

    public struct Bounds
    {
        public Vector3 center { get; set; }
        public Vector3 size { get; set; }
        public Vector3 min => center - size * 0.5f;
        public Vector3 max => center + size * 0.5f;
        public Bounds(Vector3 center, Vector3 size) { this.center = center; this.size = size; }
        public void SetMinMax(Vector3 min, Vector3 max) => this = new Bounds((min + max) * 0.5f, max - min);
        public void Encapsulate(Vector3 point) => SetMinMax(Vector3.Min(min, point), Vector3.Max(max, point));
        public void Encapsulate(Bounds bounds) { Encapsulate(bounds.min); Encapsulate(bounds.max); }
        public void Expand(float amount) => size += new Vector3(amount, amount, amount);
        public void Expand(Vector3 amount) => size += amount;
    }

    public struct Plane
    {
        public Vector3 normal { get; set; }
        public float distance { get; set; }
        public Plane(Vector3 inNormal, float d) { normal = inNormal; distance = d; }
        public Plane flipped => new Plane(normal * -1f, -distance);
        public void Flip() => this = flipped;
        public void Translate(Vector3 translation) => this = Translate(this, translation);
        public static Plane Translate(Plane plane, Vector3 translation) =>
            new Plane(plane.normal, plane.distance + Vector3.Dot(plane.normal, translation));
    }

    public struct Color32
    {
        public byte r, g, b, a;
        public Color32(byte r, byte g, byte b, byte a) { this.r = r; this.g = g; this.b = b; this.a = a; }
    }

    public struct Color
    {
        public float r, g, b, a;
        public Color(float r, float g, float b, float a) { this.r = r; this.g = g; this.b = b; this.a = a; }
        public Color(float r, float g, float b) : this(r, g, b, 1f) { }
        public static Color white => new Color(1, 1, 1);
        public static Color Lerp(Color a, Color b, float t) => new Color(
            a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t, a.a + (b.a - a.a) * t);
        public override string ToString() => $"RGBA({r:F3}, {g:F3}, {b:F3}, {a:F3})";
    }

    public static class Mathf
    {
        public static float Max(float a, float b) => a > b ? a : b;
        public static int Max(int a, int b) => a > b ? a : b;
        public static float Abs(float f) => Math.Abs(f);
        public static float Clamp01(float value) => value < 0f ? 0f : value > 1f ? 1f : value;
        public static int FloorToInt(float f) => (int)Math.Floor(f);
        public static int RoundToInt(float f) => (int)Math.Round(f);
    }
}

namespace TMPro
{
    public class TextMeshPro : UnityEngine.Component { public string text { get; set; } = ""; }
}
