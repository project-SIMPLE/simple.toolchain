using UnityEngine;
using UnityEngine.InputSystem;





public class MoveHorizontal : InputData
{
    
    [SerializeField] public float speed = 2.0f;
    [SerializeField] public float speedRotation = 10.0f;
    [SerializeField] public bool Strafe = false;
    [SerializeField] private InputActionReference Stick;

    private Camera cachedMainCamera;
     
    // ############################################################

    private void FixedUpdate()
    {
        if (SimulationManager.Instance != null && SimulationManager.Instance.IsGameState(GameState.GAME))
            MoveHorizontally();
    }

    // ############################################################

    private void MoveHorizontally()
    {
        if (Stick == null || Stick.action == null || transform.parent == null) return;
        if (cachedMainCamera == null) cachedMainCamera = Camera.main;
        if (cachedMainCamera == null) return;

        Vector2 val = Stick.action.ReadValue<Vector2>();
        Vector3 vectF = cachedMainCamera.transform.forward;
        vectF.y = 0;
        vectF = Vector3.Normalize(vectF);

        transform.parent.position += (vectF * speed * Time.fixedDeltaTime * val.y);

        if (Strafe)
        {
            Vector3 vectR = cachedMainCamera.transform.right;
            vectR.y = 0;
            vectR = Vector3.Normalize(vectR);

            transform.parent.position += (vectR * speed * Time.fixedDeltaTime * val.x);
        }
        else
        {
            transform.parent.Rotate(Vector3.up, Time.fixedDeltaTime * speedRotation * val.x);
        }
    }
}
