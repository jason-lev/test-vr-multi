using System.Diagnostics;
using UnityEngine;

public class AvatarSwitcherButton : MonoBehaviour
{
    public int id;
    public void OnClick()
    {
        UnityToXsensData.avatarID = id;
        // UnityEngine.Debug.Log("hallo i am button and " + UnityToXsensData.avatarID);
    }
}
