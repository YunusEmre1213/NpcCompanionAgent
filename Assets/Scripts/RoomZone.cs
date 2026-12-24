using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(BoxCollider))]
public class RoomZone : MonoBehaviour
{
    public static readonly List<RoomZone> All = new List<RoomZone>();

    private BoxCollider box;

    public string RoomId { get; private set; }

    public Bounds WorldBounds => box.bounds;

    public Vector3 FlatCenter
    {
        get
        {
            Vector3 p = box.bounds.center;
            p.y = 0f;
            return p;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        All.Clear();
    }

    private void Awake()
    {
        box = GetComponent<BoxCollider>();
       
        RoomId = gameObject.name.Replace("Room_", "").ToLowerInvariant() + "_room";
    }

    private void OnEnable()
    {
        All.Add(this);
    }

    private void OnDisable()
    {
        All.Remove(this);
    }

    public bool Contains(Vector3 pos)
    {
        Bounds b = box.bounds;
        return pos.x >= b.min.x && pos.x <= b.max.x &&
               pos.z >= b.min.z && pos.z <= b.max.z;
    }

    public static string GetRoomIdAt(Vector3 pos)
    {
        for (int i = 0; i < All.Count; i++)
        {
            if (All[i].Contains(pos)) return All[i].RoomId;
        }
        return "doorway";
    }

    public static RoomZone Find(string roomId)
    {
        for (int i = 0; i < All.Count; i++)
        {
            if (All[i].RoomId == roomId) return All[i];
        }
        return null;
    }

    public static string[] AllIds()
    {
        string[] ids = new string[All.Count];
        for (int i = 0; i < All.Count; i++) ids[i] = All[i].RoomId;
        return ids;
    }

    public static string ValidIdsString()
    {
        return string.Join(", ", AllIds());
    }
}