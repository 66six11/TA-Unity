using UnityEngine;

namespace TA.PixelRender
{
    // Play-mode only: editing the scene never moves the user's objects.
    public sealed class PixelMotionDemo : MonoBehaviour
    {
        public Vector3 translation=new Vector3(.3f,0,0);
        public Vector3 rotation=new Vector3(0,20,0);
        [Min(.1f)]public float period=6;
        Vector3 origin;Quaternion orientation;float start;
        void OnEnable(){origin=transform.localPosition;orientation=transform.localRotation;start=Time.time;}
        void Update(){float wave=Mathf.Sin((Time.time-start)*2*Mathf.PI/period);transform.localPosition=origin+translation*wave;transform.localRotation=orientation*Quaternion.Euler(rotation*wave);}
        void OnDisable(){transform.localPosition=origin;transform.localRotation=orientation;}
    }
}
