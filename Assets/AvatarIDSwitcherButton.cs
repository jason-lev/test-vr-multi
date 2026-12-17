using UnityEngine;

public class AvatarIDSwitcherButton : MonoBehaviour
{
    public int id;
    public void OnClick()
    {
        UnityToXsensData.characterID = id;
        // UnityEngine.Debug.Log("hallo i am button and NETWORK STREAM " + UnityToXsensData.avatarID);
    }
}
