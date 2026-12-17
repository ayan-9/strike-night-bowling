using UnityEngine;

/// <summary>Forwards pin collisions to the game (sounds, impact detection).</summary>
public class BowlingCollisionRelay : MonoBehaviour
{
    [System.NonSerialized] public BowlingSandbox game;
    [System.NonSerialized] public float lastSoundTime = -1f;

    void OnCollisionEnter(Collision c)
    {
        if (game != null) game.OnRelayCollision(this, c);
    }
}
