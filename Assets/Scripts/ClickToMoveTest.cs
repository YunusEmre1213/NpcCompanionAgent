using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;

[RequireComponent(typeof(NavMeshAgent))]
public class ClickToMoveTest : MonoBehaviour
{
    [SerializeField] private Camera cam;
    private NavMeshAgent agent;

    private void Awake()
    {
        agent = GetComponent<NavMeshAgent>();
        if (cam == null) cam = Camera.main;
    }

    private void Update()
    {
        if (Mouse.current == null) return;
        if (!Mouse.current.leftButton.wasPressedThisFrame) return;

        Vector2 screenPos = Mouse.current.position.ReadValue();
        Ray ray = cam.ScreenPointToRay(screenPos);

     
        if (Physics.Raycast(ray, out RaycastHit hit, 200f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            if (NavMesh.SamplePosition(hit.point, out NavMeshHit navHit, 1.0f, NavMesh.AllAreas))
            {
                agent.SetDestination(navHit.position);
                Debug.Log("Hedef: " + navHit.position);
            }
            else
            {
                Debug.Log("Buraya yürünemez (NavMesh dýþý): " + hit.point);
            }
        }
    }
}