using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;

[DefaultExecutionOrder(10000)]
public class MonsterSortingOrderManager : MonoBehaviour
{
    private static readonly List<MonsterSortingOrder> activeSorters = new();
    private static MonsterSortingOrderManager instance;
    private static int nextStableSortIndex;
    private static bool membershipChanged;
    private static readonly ProfilerMarker SortMarker = new("ProjectS.MonsterSorting.SortAndApply");
    private static readonly System.Comparison<MonsterSortingOrder> SortComparison = CompareSorters;
    private static readonly IComparer<MonsterSortingOrder> InsertionComparer =
        Comparer<MonsterSortingOrder>.Create(SortComparison);
#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
    internal static int PassCount { get; private set; }
    internal static int FullSortCount { get; private set; }
    internal static int OrderPassCount { get; private set; }
    internal static int SharedProjectionCount { get; private set; }
#endif

    public static void Register(MonsterSortingOrder sorter)
    {
        if (sorter == null || activeSorters.Contains(sorter))
        {
            return;
        }

        EnsureInstance();
        sorter.StableSortIndex = nextStableSortIndex++;
        activeSorters.Add(sorter);
        membershipChanged = true;
    }

    public static void Unregister(MonsterSortingOrder sorter)
    {
        if (sorter == null)
        {
            return;
        }

        if (activeSorters.Remove(sorter))
        {
            membershipChanged = true;
        }
        sorter.StableSortIndex = -1;
    }

    public static void ApplyNow()
    {
        if (activeSorters.Count <= 0)
        {
            return;
        }

        SortAndApply(force: true);
    }

    private static void EnsureInstance()
    {
        if (instance != null)
        {
            return;
        }

        GameObject managerObject = new(nameof(MonsterSortingOrderManager));
        instance = managerObject.AddComponent<MonsterSortingOrderManager>();
    }

    private void LateUpdate()
    {
        SortAndApply(force: false);
    }

    private static void SortAndApply(bool force)
    {
        using var scope = SortMarker.Auto();
        Camera sharedCamera = null;
        bool multipleCameras = false;
        for (int index = activeSorters.Count - 1; index >= 0; index--)
        {
            MonsterSortingOrder sorter = activeSorters[index];
            if (sorter == null || !sorter.isActiveAndEnabled)
            {
                activeSorters.RemoveAt(index);
                membershipChanged = true;
                continue;
            }

            if (index == activeSorters.Count - 1)
                sharedCamera = sorter.SortingCamera;
            else if (!multipleCameras && !ReferenceEquals(sharedCamera, sorter.SortingCamera)
                     && sharedCamera != sorter.SortingCamera)
                multipleCameras = true;
        }

        if (activeSorters.Count <= 0)
        {
            return;
        }

        // A single projection is valid only if every target uses the same camera.
        Camera defaultCamera = multipleCameras || sharedCamera == null ? Camera.main : sharedCamera;
        Vector2? clipY = multipleCameras ? null : GetClipY(defaultCamera);
#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
        PassCount++;
        if (clipY.HasValue) SharedProjectionCount++;
#endif
        bool apply = force || membershipChanged;
        for (int index = 0; index < activeSorters.Count; index++)
        {
            apply |= activeSorters[index].SampleSortDepth(defaultCamera, clipY);
        }

        bool reordered = RestoreOrder();
        membershipChanged = false;
        if (!apply && !reordered) return;

#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
        OrderPassCount++;
#endif
        int nextSortingOrder = activeSorters[0].BaseSortingOrder;
        for (int index = 0; index < activeSorters.Count; index++)
        {
            MonsterSortingOrder sorter = activeSorters[index];
            nextSortingOrder = Mathf.Max(nextSortingOrder, sorter.BaseSortingOrder);
            sorter.ApplySortingOrder(nextSortingOrder, force);
            nextSortingOrder += sorter.OrderStep;
        }
    }

    // In an upright orthographic view clip Y is a linear function of world Y alone.
    // Keep the original viewport calculation for perspective, rotated or custom views.
    private static Vector2? GetClipY(Camera camera)
    {
        if (camera == null || !camera.orthographic || camera.stereoEnabled) return null;
        Matrix4x4 vp = camera.projectionMatrix * camera.worldToCameraMatrix;
        if (vp.m10 != 0f || vp.m12 != 0f || vp.m11 <= 0f ||
            vp.m30 != 0f || vp.m31 != 0f || vp.m32 != 0f || vp.m33 != 1f) return null;
        return new Vector2(vp.m11, vp.m13);
    }

    private static bool RestoreOrder()
    {
        // Repair small crossings in the previous frame's order. Bound the total
        // shifts so mass knockback cannot turn this pass into a quadratic sort.
        int budget = Mathf.Max(4, activeSorters.Count / 4);
        bool moved = false;
        for (int i = 1; i < activeSorters.Count; i++)
        {
            MonsterSortingOrder item = activeSorters[i];
            if (CompareSorters(activeSorters[i - 1], item) <= 0) continue;

            // Registration appends to the list. The prefix is now sorted, so
            // insert the last target once, even if its feet are below other spawns.
            if (membershipChanged && i == activeSorters.Count - 1)
            {
                int position = activeSorters.BinarySearch(0, i, item, InsertionComparer);
                activeSorters.RemoveAt(i);
                activeSorters.Insert(position < 0 ? ~position : position, item);
                return true;
            }

            int j = i;
            do
            {
                if (budget == 0)
                {
                    // Restore the item held outside the list before falling back.
                    activeSorters[j] = item;
#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
                    FullSortCount++;
#endif
                    activeSorters.Sort(SortComparison);
                    return true;
                }
                activeSorters[j] = activeSorters[j - 1];
                j--;
                budget--;
            }
            while (j > 0 && CompareSorters(activeSorters[j - 1], item) > 0);
            activeSorters[j] = item;
            moved = true;
        }
        return moved;
    }

    private static int CompareSorters(MonsterSortingOrder left, MonsterSortingOrder right)
    {
        int baseOrderCompare = left.BaseSortingOrder.CompareTo(right.BaseSortingOrder);
        if (baseOrderCompare != 0)
        {
            return baseOrderCompare;
        }

        // This tolerance selects a more precise comparison. It never declares
        // a tie: only the original viewport calculation can do that.
        const float projectionGuard = 0.00001f;
        int depthCompare = Mathf.Abs(left.SortDepth - right.SortDepth) <= projectionGuard
            ? left.GetViewportDepth().CompareTo(right.GetViewportDepth())
            : left.SortDepth.CompareTo(right.SortDepth);
        if (depthCompare != 0)
        {
            return depthCompare;
        }

        return left.StableSortIndex.CompareTo(right.StableSortIndex);
    }

    private void OnDestroy()
    {
        if (instance == this)
        {
            instance = null;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        activeSorters.Clear();
        membershipChanged = false;
        instance = null;
        nextStableSortIndex = 0;
#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
        PassCount = FullSortCount = OrderPassCount = SharedProjectionCount = 0;
#endif
    }
}
