/// <summary>
/// Optional interface for a custom XR Player prefab controller to receive
/// movement lock/unlock and speed/parameter updates directly from GAMA
/// without relying on legacy "locomotion" or "move" GameObject tags.
/// </summary>
public interface IGamaPlayerController
{
    void SetMovementEnabled(bool enabled);
    void ApplyGamaParameters(ConnectionParameter parameters);
}
