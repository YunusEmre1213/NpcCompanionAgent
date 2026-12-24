using UnityEngine;
using UnityEngine.AI;

// Yoldaşın yürüme/koşma animasyonunu NavMeshAgent hızına bağlar.
// Oyuncunun Animator'ında "Speed" 0..1 aralığında (0.5 = yürüme, 1 = koşu).
[RequireComponent(typeof(NavMeshAgent))]
public class CompanionAnimator : MonoBehaviour
{
    [Tooltip("Bu hızda animasyon 'Speed = 1' (tam koşu) olur")]
    [SerializeField] private float runSpeedReference = 9f;

    private NavMeshAgent agent;
    private Animator anim;

    private void Awake()
    {
        agent = GetComponent<NavMeshAgent>();
        anim = GetComponentInChildren<Animator>();
        if (anim != null) anim.applyRootMotion = false; // hareketi NavMeshAgent yönetir
    }

    private void Update()
    {
        if (anim == null) return;
        anim.SetFloat("Speed", Mathf.Clamp01(agent.velocity.magnitude / runSpeedReference));
    }
}
