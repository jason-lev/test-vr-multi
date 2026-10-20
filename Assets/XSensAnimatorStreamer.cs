using UnityEngine;
using Unity.Netcode;

public class XSensAnimatorStreamer : NetworkBehaviour
{
    // Start is called once before the first execution of Update after the MonoBehaviour is created
    HumanPose humanPose;
    HumanPoseHandler humanPoseHandler;
    public Animator animator;
    void Start()
    {
        humanPoseHandler = new HumanPoseHandler(animator.avatar, animator.transform);
        humanPose = new HumanPose();
    }

    // Update is called once per frame
    void Update()
    {
        if(IsOwner)
        {
            humanPoseHandler.GetHumanPose(ref humanPose);
        } else
        {
            humanPoseHandler.SetHumanPose(ref humanPose);
        }
    }
}
