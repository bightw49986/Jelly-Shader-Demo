using UnityEngine;
using Unity.Profiling;
using UnityEngine.InputSystem;

public class Jellyfier : MonoBehaviour
{
    #region SerializeFields
    [SerializeField]
    private float bounceSpeed;

    [Range(0f, 1f)]
    [SerializeField]
    private float stiffness;

    [SerializeField]
    private float pressure;

    [SerializeField]
    private InputActionReference inputActionReference;
    #endregion

    #region Fields
    private MeshFilter meshFilter;
    private Mesh mesh;

    private Vector3[] initialVertices;
    private Vector3[] currentVertices;
    private Vector3[] vertexVelocities;

    private static readonly ProfilerMarker UpdateVerticesMarker = new ProfilerMarker("Jellyfier.UpdateVertices");
    private static readonly ProfilerMarker ApplyPressureMarker = new ProfilerMarker("Jellyfier.ApplyPressureToPoint");

    #endregion

    #region MonoBehaviours
    private void Awake()
    {
        meshFilter = GetComponent<MeshFilter>();
        mesh = meshFilter.mesh;
    }

    private void OnEnable()
    {
        UpdateInitialVertices();
        inputActionReference.action.performed += OnTestPerformed;
        inputActionReference.action.Enable();
    }

    private void OnDisable()
    {
        inputActionReference.action.performed -= OnTestPerformed;
        inputActionReference.action.Disable();
    }

    private void FixedUpdate()
    {
        UpdateVertices();

        void UpdateVertices()
        {
            using (UpdateVerticesMarker.Auto())
            {
                for (int i = 0; i < currentVertices.Length; i++)
                {
                    Vector3 currentDisplacement = currentVertices[i] - initialVertices[i];
                    vertexVelocities[i] -= bounceSpeed * Time.fixedDeltaTime * currentDisplacement;
                    vertexVelocities[i] *= 1f - stiffness * Time.fixedDeltaTime;
                    currentVertices[i] += vertexVelocities[i] * Time.fixedDeltaTime;
                }

                mesh.vertices = currentVertices;
                mesh.RecalculateBounds();
                mesh.RecalculateNormals();
                mesh.RecalculateTangents();
            }
        }
    }
    #endregion

    #region Public Methods
    public void UpdateInitialVertices()
    {
        initialVertices = mesh.vertices;
        currentVertices = new Vector3[initialVertices.Length];
        vertexVelocities = new Vector3[initialVertices.Length];
        for (int i = 0; i < initialVertices.Length; i++)
        {
            currentVertices[i] = initialVertices[i];
        }
    }

    public void ApplyPressureToPoint(Vector3 worldPosition, float pressure)
    {
        //We need to loop through every single vertice and apply the pressure to it.
        using (ApplyPressureMarker.Auto())
        {
            for (int i = 0; i < currentVertices.Length; i++)
            {
                ApplyPressureToVertex(i, worldPosition, pressure);
            }
        }

        void ApplyPressureToVertex(int index, Vector3 position, float pressure)
        {
            Vector3 distanceVerticePoint = currentVertices[index] - transform.InverseTransformPoint(position);

            float adaptedPressure = pressure / (1f + distanceVerticePoint.sqrMagnitude);
            float velocity = adaptedPressure * Time.deltaTime;

            vertexVelocities[index] += distanceVerticePoint.normalized * velocity;
        }
    }
    #endregion

    private void OnTestPerformed(InputAction.CallbackContext _) => Test();

    private void Test()
    {
        var direction = Quaternion.Euler(new Vector3(Random.Range(0, 360), Random.Range(0, 360), Random.Range(0, 360))) * Vector3.forward;
        var point = transform.position + direction;
        ApplyPressureToPoint(point, pressure);
    }
}

