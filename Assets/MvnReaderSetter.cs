using UnityEngine;
using TMPro;

public class MvnReaderSetter : MonoBehaviour
{
    // Start is called once before the first execution of Update after the MonoBehaviour is created
    public TMP_Text t;
    public MvnJointAngleReader j;
    void Start()
    {
        
    }

    // Update is called once per frame
    void Update()
    {
        UnityEngine.Debug.Log("hello");
        t.text = j.GetFormatted((byte)UnityToXsensData.characterID);
    }
}
