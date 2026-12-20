#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Threading.Tasks;
using UnityEngine;

namespace Aaris.MapReview
{
    // Clone on the Unity thread. The worker owns only its clone and leaves
    // any pre-existing JVM attachment on a pooled thread to Unity.
    internal static class AarisAndroidWorker
    {
        internal static Task<T> Run<T>(AndroidJavaObject source, Func<AndroidJavaObject, T> query,
            T attachFailure)
        {
            AndroidJavaObject owned = source.CloneReference();
            try
            {
                return Task.Run(() =>
                {
                    T value = attachFailure;
                    bool entered = false;
                    Exception error = null;
                    try
                    {
                        AndroidJNI.InvokeAttached(() =>
                        {
                            entered = true;
                            // Return normally through the JNI attachment scope
                            // even when a vendor service or Dispose throws.
                            try { using (owned) value = query(owned); }
                            catch (Exception ex) { error = ex; }
                        });
                    }
                    finally
                    {
                        if (!entered)
                            UnityEngine.Android.AndroidApplication.InvokeOnUnityMainThread(owned.Dispose);
                    }
                    if (error != null)
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
                    return value;
                });
            }
            catch
            {
                owned.Dispose();
                throw;
            }
        }
    }
}
#endif
