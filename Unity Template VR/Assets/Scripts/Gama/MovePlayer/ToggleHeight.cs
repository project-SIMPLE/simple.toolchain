using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit;

public class ToggleHeight : MonoBehaviour
{
    [SerializeField] private InputActionReference toggleHeightAction;
    [SerializeField] private float maxHeight;
    [SerializeField] private float minHeight;
    [SerializeField] private Transform controllerTransform;

    [Header("Boundaries of the map")]
    [SerializeField] private float minX = 180;
    [SerializeField] private float maxX = 666;
    [SerializeField] private float minY = -1057;
    [SerializeField] private float maxY = -328;

    private bool highPosition = true;

    // ############################################################

    void OnEnable()
    {
        if (toggleHeightAction != null && toggleHeightAction.action != null)
            toggleHeightAction.action.performed += HandleToggleHeight;
    }

    void OnDisable()
    {
        if (toggleHeightAction != null && toggleHeightAction.action != null)
            toggleHeightAction.action.performed -= HandleToggleHeight;
    }

    // ############################################################

    private void HandleToggleHeight(InputAction.CallbackContext obj)
    {
        if (SimulationManager.Instance != null && SimulationManager.Instance.IsGameState(GameState.GAME))
            toggleHeight();
    }

    // ############################################################

    private void toggleHeight()
    {
        if (highPosition)
        {
            if (controllerTransform == null)
            {
                transform.position = new Vector3(transform.position.x, minHeight, transform.position.z);
            }
            else
            {
                Vector3 controllerPos = controllerTransform.position;
                Vector3 controllerDir = controllerTransform.forward;
                Vector3 planePos = Vector3.zero;
                Vector3 planeNormal = Vector3.up;
                float denom = Vector3.Dot(planeNormal, controllerDir);

                if (Mathf.Abs(denom) > 1e-5f)
                {
                    float t = Vector3.Dot(planeNormal, planePos - controllerPos) / denom;
                    if (t > 0f)
                    {
                        Vector3 intersectionPoint = controllerPos + t * controllerDir;
                        transform.position = new Vector3(
                            Math.Clamp(intersectionPoint.x, minX, maxX),
                            minHeight,
                            Math.Clamp(intersectionPoint.z, minY, maxY));
                    }
                    else
                    {
                        transform.position = new Vector3(
                            Math.Clamp(transform.position.x, minX, maxX),
                            minHeight,
                            Math.Clamp(transform.position.z, minY, maxY));
                    }
                }
                else
                {
                    transform.position = new Vector3(
                        Math.Clamp(transform.position.x, minX, maxX),
                        minHeight,
                        Math.Clamp(transform.position.z, minY, maxY));
                }
            }
        }
        else
        {
            transform.position = new Vector3(transform.position.x, maxHeight, transform.position.z);
        }
        highPosition = !highPosition;
    }
}
