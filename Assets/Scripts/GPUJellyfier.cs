using System;
using UnityEngine;
using Unity.Profiling;
using UnityEngine.InputSystem;


public class GPUJellyfier : MonoBehaviour
{
    #region Consts
    private const int BUFFER_STRIDE = 12; // 存Vector3所以一個元素需要4 * 3 = 12個bytes
    private const string INITIAL_POSITION_BUFFER_NAME = "InitialPositionBuffer";
    private const string KERNAL_NAME = "CSMain";
    private const string POSITION_BUFFER_NAME = "PositionBuffer";
    private const string VELOCITY_BUFFER_NAME = "VelocityBuffer";
    private const string SHADER_PROPERTY_CURRENT_POSITION = "_CurrentPosition";
    private const string PROPERTY_NAME_TIME = "Time";
    private const string PROPERTY_NAME_BOUNCE_SPEED = "BounceSpeed";
    private const string PROPERTY_NAME_STIFFNESS = "Stiffness";
    private const string PROPERTY_NAME_POINT = "Point";
    #endregion

    #region SerializeFields
    [SerializeField]
    private MeshFilter meshFilter;

    [SerializeField]
    private float bounceSpeed;

    [Range(0f, 1f)]
    [SerializeField]
    private float stiffness;

    [SerializeField]
    private float pressure;

    [SerializeField]
    private ComputeShader updateVelocityShader;

    [SerializeField]
    private ComputeShader applyForceShader;

    [SerializeField]
    private MeshRenderer meshRenderer;

    [SerializeField]
    private InputActionReference inputActionReference;
    #endregion

    private int kernalIndex = -1;
    private Material jellyMaterial;
    private ComputeBuffer initialPositions;
    private ComputeBuffer currentPositions;
    private ComputeBuffer velocities;

    private static readonly ProfilerMarker UpdateVerticesMarker = new ProfilerMarker("GPUJellyfier.UpdateVertices");
    private static readonly ProfilerMarker ApplyPressureMarker = new ProfilerMarker("GPUJellyfier.ApplyPressureToPoint");

    private void OnEnable()
    {
        InitializeShader();
        InitializeInput();

        void InitializeShader()
        {
            var mesh = meshFilter.mesh;
            initialPositions = new ComputeBuffer(mesh.vertexCount, BUFFER_STRIDE);
            Vector3[] positions = mesh.vertices;
            Vector3[] velocityArray = new Vector3[positions.Length];
            initialPositions.SetData(positions);
            currentPositions = new ComputeBuffer(mesh.vertexCount, BUFFER_STRIDE);
            currentPositions.SetData(positions);
            velocities = new ComputeBuffer(mesh.vertexCount, BUFFER_STRIDE);
            velocities.SetData(velocityArray);
            jellyMaterial = meshRenderer.material;
            jellyMaterial.EnableKeyword("_USE_COMPUTE_BUFFER");
            jellyMaterial.SetBuffer(SHADER_PROPERTY_CURRENT_POSITION, currentPositions);
            kernalIndex = applyForceShader.FindKernel(KERNAL_NAME);
        }

        void InitializeInput()
        {
            inputActionReference.action.performed += OnTestPerformed;
            inputActionReference.action.Enable();
        }
    }

    private void OnDisable()
    {
        FinalizeShader();
        FinalizeInput();

        void FinalizeShader()
        {
            initialPositions.Release();
            currentPositions.Release();
            velocities.Release();
            initialPositions.Dispose();
            velocities.Dispose();
            currentPositions.Dispose();
            jellyMaterial.DisableKeyword("_USE_COMPUTE_BUFFER");
        }

        void FinalizeInput()
        {
            inputActionReference.action.performed -= OnTestPerformed;
            inputActionReference.action.Disable();
        }
    }

    private void FixedUpdate()
    {
        UpdateVelocity();

        void UpdateVelocity()
        {
            using (UpdateVerticesMarker.Auto())
            {
                if (kernalIndex < 0)
                {
                    throw new Exception($"[GPUJellyfier]UpdateVelocity:: failed, not initialized.");
                }
                var time = Time.deltaTime;
                updateVelocityShader.SetBuffer(kernalIndex, INITIAL_POSITION_BUFFER_NAME, initialPositions);
                updateVelocityShader.SetBuffer(kernalIndex, POSITION_BUFFER_NAME, currentPositions);
                updateVelocityShader.SetBuffer(kernalIndex, VELOCITY_BUFFER_NAME, velocities);
                updateVelocityShader.SetFloat(PROPERTY_NAME_TIME, time);
                updateVelocityShader.SetFloat(PROPERTY_NAME_BOUNCE_SPEED, bounceSpeed);
                updateVelocityShader.SetFloat(PROPERTY_NAME_STIFFNESS, stiffness);
                updateVelocityShader.Dispatch(kernalIndex, (currentPositions.count + 63) / 64, 1, 1);
            }
        }
    }

    private void OnTestPerformed(InputAction.CallbackContext _) => Test();

    public void ApplyPressureToPoint(Vector3 worldPosition, float pressure)
    {
        using (ApplyPressureMarker.Auto())
        {
            if (kernalIndex < 0)
            {
                throw new Exception($"[GPUJellyfier]ApplyPressureToPoint:: failed, not initialized.");
            }
            var localPosition = transform.InverseTransformPoint(worldPosition);
            var time = Time.deltaTime;
            applyForceShader.SetBuffer(kernalIndex, VELOCITY_BUFFER_NAME, velocities);
            applyForceShader.SetBuffer(kernalIndex, POSITION_BUFFER_NAME, currentPositions);
            applyForceShader.SetFloats(PROPERTY_NAME_POINT, localPosition.x, localPosition.y, localPosition.z);
            applyForceShader.SetFloat("Pressure", pressure);
            applyForceShader.SetFloat(PROPERTY_NAME_TIME, time);
            applyForceShader.Dispatch(kernalIndex, (currentPositions.count + 63) / 64, 1, 1);
        }
    }

    public void Test()
    {
        var direction = Quaternion.Euler(new Vector3(UnityEngine.Random.Range(0, 360), UnityEngine.Random.Range(0, 360), UnityEngine.Random.Range(0, 360))) * Vector3.forward;
        var point = transform.position + direction;
        ApplyPressureToPoint(point, pressure);
    }
}


