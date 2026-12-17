using UnityEngine;
using Unity.Netcode;
using System.Security.Cryptography;
using System;
using Movella.Xsens.Editor;
using System.Numerics;

public struct NetworkHumanPose : INetworkSerializable, IEquatable<NetworkHumanPose>
{
    public UnityEngine.Vector3 bodyPosition;
    public UnityEngine.Quaternion bodyRotation;
    public float[] muscles; // Note: Netcode requires fixed or known-size arrays for performance, or manual loop writing

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref bodyPosition);
        serializer.SerializeValue(ref bodyRotation);
        
        // Handle muscles array synchronization
        int muscleLength = muscles != null ? muscles.Length : 0;
        serializer.SerializeValue(ref muscleLength);

        if (serializer.IsReader)
        {
            muscles = new float[muscleLength];
        }

        for (int i = 0; i < muscleLength; i++)
        {
            serializer.SerializeValue(ref muscles[i]);
        }
    }

    public bool Equals(NetworkHumanPose other)
    {
        // Implement comparison logic to determine if the values have changed
        if (bodyPosition != other.bodyPosition || bodyRotation != other.bodyRotation) 
            return false;

        if (muscles == null || other.muscles == null) 
            return muscles == other.muscles;

        if (muscles.Length != other.muscles.Length) 
            return false;

        for (int i = 0; i < muscles.Length; i++)
        {
            if (!Mathf.Approximately(muscles[i], other.muscles[i])) 
                return false;
        }

        return true;
    }

    // Always override Equals(object) and GetHashCode when implementing IEquatable
    public override bool Equals(object obj) => obj is NetworkHumanPose other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(bodyPosition, bodyRotation, muscles);
}

public class XSensAnimatorStreamer : NetworkBehaviour
{
    // Start is called once before the first execution of Update after the MonoBehaviour is created
    public NetworkVariable<NetworkHumanPose> humanPose = new NetworkVariable<NetworkHumanPose>();
    public HumanPoseHandler humanPoseHandler;
    public Animator animator;
    public Animator[] humanAnimators;
    public GameObject[] humanObjects;
    public NetworkVariable<ulong> id;
    public GameObject avatar;
    [SerializeField] private MonoBehaviour[] xsensScripts;
    public GameObject[] avatarMeshes;
    public GameObject[] avatarMeshHeadBones;
    public NetworkVariable<int> avatarID; // mesh
    void Start()
    {
        humanPoseHandler = new HumanPoseHandler(animator.avatar, animator.transform);
        humanPoseHandler = new HumanPoseHandler(humanAnimators[0].avatar, humanAnimators[0].transform);
        // humanPose.Value = new HumanPose();

        if(IsOwner)
        {
            id.Value = NetworkObject.NetworkObjectId;
            foreach(MonoBehaviour mb in xsensScripts)
            {
                mb.enabled = true;   
            }
            avatarID.Value = 0;
        } else
        {
            avatar.transform.localPosition = UnityEngine.Vector3.zero;
            foreach(GameObject h in humanObjects)
            {
                h.transform.localPosition = UnityEngine.Vector3.zero;
            }
            foreach(MonoBehaviour mb in xsensScripts)
            {
                mb.enabled = false;   
            }
        }
    }

    HumanPose NetworkHPtoHP(NetworkHumanPose orig)
    {
        HumanPose h = new HumanPose();
        h.bodyPosition = orig.bodyPosition;
        h.bodyRotation = orig.bodyRotation;
        h.muscles = new float[95];
        for(int i = 0; i < orig.muscles.Length; ++i)
            h.muscles[i] = orig.muscles[i];
        return h;
    }

    NetworkHumanPose HPtoNetworkHP(HumanPose orig)
    {
        NetworkHumanPose h = new NetworkHumanPose();
        h.bodyPosition = orig.bodyPosition;
        h.bodyRotation = orig.bodyRotation;
        h.muscles = new float[95];
        for(int i = 0; i < orig.muscles.Length; ++i)
            h.muscles[i] = orig.muscles[i];
        return h;
    }

    // Update is called once per frame
    void Update()
    {
        HumanPose temp = new HumanPose();
        if(IsOwner)
        {
            humanPoseHandler.GetHumanPose(ref temp);
            // Debug.Log("This thing is " + id.Value + " and I AM the father");
            humanPose.Value = HPtoNetworkHP(temp);

            if(avatarID.Value != UnityToXsensData.avatarID)
            {
                humanPoseHandler = new HumanPoseHandler(
                    humanAnimators[UnityToXsensData.avatarID].avatar, 
                    humanAnimators[UnityToXsensData.avatarID].transform);
            }
            avatarID.Value = UnityToXsensData.avatarID;
            for(int i = 0; i < avatarMeshes.Length; ++i)
            {
                avatarMeshes[i].SetActive(i == avatarID.Value);
            }

            foreach(GameObject b in avatarMeshHeadBones)
            {
                b.transform.localScale = new UnityEngine.Vector3 (0,0,0);
                // UnityEngine.Debug.Log("ZERO");
            }
        } else
        {
            temp = NetworkHPtoHP(humanPose.Value);
            // Debug.Log("This thing is " + id.Value + " and I am NOT the father");

            humanPoseHandler.SetHumanPose(ref temp);

            for(int i = 0; i < avatarMeshes.Length; ++i)
            {
                avatarMeshes[i].SetActive(i == avatarID.Value);
            }
        }
    }
}

internal class XsensDevice
{
}