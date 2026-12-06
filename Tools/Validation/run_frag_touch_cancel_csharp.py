#!/usr/bin/env python3
"""Compile the exact production FRAG pointer handler with a deterministic touch boundary.

This does not emulate PhysX, native Android input delivery, or the grenade itself.
It isolates the real AarisFragTouchPreview class and checks its release authority.
Unity's installed PointerInputModule/StandaloneInputModule must separately confirm
that TouchPhase.Canceled maps to PointerUp before PointerExit.
All compilation products and logs stay below /tmp.
"""
from __future__ import annotations

import argparse
import pathlib
import shutil
import subprocess
import sys
import tempfile

STUBS = r"""
using System;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
namespace UnityEngine {
    public class Transform { }
    public class RectTransform : Transform { }
    public class MonoBehaviour { public Transform transform = new RectTransform(); }
    public struct Vector2 {
        public float x, y;
        public Vector2(float x, float y) { this.x=x; this.y=y; }
    }
    public enum TouchPhase { Began, Moved, Stationary, Ended, Canceled }
    public struct Touch { public int fingerId; public TouchPhase phase; }
    public static class Input {
        public static Touch[] touches = new Touch[0];
        public static int touchCount { get { return touches.Length; } }
        public static Touch GetTouch(int i) { return touches[i]; }
    }
    public static class RectTransformUtility {
        public static bool inside = true;
        public static bool RectangleContainsScreenPoint(RectTransform rect, Vector2 point, object camera) {
            return inside;
        }
    }
}
namespace UnityEngine.EventSystems {
    public class BaseEventData { }
    public class PointerEventData : BaseEventData {
        public enum InputButton { Left, Right, Middle }
        public int pointerId;
        public InputButton button;
        public Vector2 position;
        public object pressEventCamera;
    }
    public interface IPointerDownHandler { void OnPointerDown(PointerEventData data); }
    public interface IPointerUpHandler { void OnPointerUp(PointerEventData data); }
    public interface IPointerExitHandler { void OnPointerExit(PointerEventData data); }
    public interface ICancelHandler { void OnCancel(BaseEventData data); }
    public class BaseInputModule { }
    public class StandaloneInputModule : BaseInputModule { }
    public class EventSystem {
        public static EventSystem current = new EventSystem();
        public BaseInputModule currentInputModule = new StandaloneInputModule();
    }
}
namespace UnityEngine.UI {
    public class Button {
        public bool isActiveAndEnabled = true;
        public bool interactable = true;
        public bool IsInteractable() { return interactable; }
    }
}
namespace Aaris.MapReview {
    public class AarisOfflineTacticalHUD {
        public bool GrenadeAiming { get; private set; }
        public int Commits;
        public void SetGrenadeAim(bool held) { GrenadeAiming=held; }
        public void CommitGrenadeAim() {
            if (GrenadeAiming) Commits++;
            GrenadeAiming=false;
        }
    }
    public static class AarisGlooTouchButton {
        public static bool IsPointerPhysicallyHeld(int pointerId) {
            foreach (var touch in Input.touches)
                if (touch.fingerId == pointerId && touch.phase != TouchPhase.Ended &&
                    touch.phase != TouchPhase.Canceled) return true;
            return false;
        }
    }
}
"""

HARNESS = r"""
namespace Aaris.MapReview {
    internal static class Runner {
        private static int failures;
        private static int checks;
        private static void Check(bool ok, string title) {
            checks++;
            Console.WriteLine((ok ? "PASS " : "FAIL ") + title);
            if (!ok) failures++;
        }
        private static PointerEventData Pointer(int id) {
            return new PointerEventData { pointerId=id,
                button=PointerEventData.InputButton.Left, position=new Vector2(50,50) };
        }
        private static void Touches(params Touch[] value) { Input.touches=value; }
        private static Touch Finger(int id, TouchPhase phase) {
            return new Touch { fingerId=id, phase=phase };
        }
        private static AarisFragTouchPreview Create(out AarisOfflineTacticalHUD owner) {
            owner=new AarisOfflineTacticalHUD();
            var preview=new AarisFragTouchPreview();
            preview.BindOwner(owner);
            preview.Bind(new Button());
            RectTransformUtility.inside=true;
            Touches();
            return preview;
        }
        public static int Main() {
            AarisOfflineTacticalHUD owner;
            var preview=Create(out owner);
            var pointer=Pointer(41);
            Touches(Finger(41,TouchPhase.Began));
            preview.OnPointerDown(pointer);
            Check(owner.GrenadeAiming, "owning press arms real production handler");
            // uGUI releases on either Ended or Canceled and sends PointerUp
            // before PointerExit, with last pointer.position still inside.
            Touches(Finger(41,TouchPhase.Canceled));
            preview.OnPointerUp(pointer);
            Check(owner.Commits==0 && !owner.GrenadeAiming,
                "Canceled owning touch rejects release without spending grenade");
            preview.OnPointerExit(pointer);
            Touches(Finger(41,TouchPhase.Began));
            preview.OnPointerDown(pointer);
            Touches(Finger(41,TouchPhase.Ended));
            preview.OnPointerUp(pointer);
            Check(owner.Commits==1 && !owner.GrenadeAiming,
                "next ordinary release works after cancellation");

            preview=Create(out owner);
            Touches(Finger(41,TouchPhase.Began));
            preview.OnPointerDown(pointer);
            Touches(Finger(41,TouchPhase.Ended));
            preview.OnPointerUp(pointer);
            preview.OnPointerUp(pointer);
            Check(owner.Commits==1 && !owner.GrenadeAiming,
                "Ended touch commits exactly once");

            preview=Create(out owner);
            Touches(Finger(41,TouchPhase.Began));
            preview.OnPointerDown(pointer);
            Touches(Finger(42,TouchPhase.Canceled),Finger(41,TouchPhase.Ended));
            preview.OnPointerUp(pointer);
            Check(owner.Commits==1,
                "unrelated canceled finger cannot discard valid owning release");

            preview=Create(out owner);
            Touches(Finger(41,TouchPhase.Began));
            preview.OnPointerDown(pointer);
            preview.OnPointerUp(Pointer(42));
            Check(owner.Commits==0 && owner.GrenadeAiming,
                "non-owning pointer cannot release grenade");
            Touches(Finger(41,TouchPhase.Ended));
            preview.OnPointerUp(pointer);
            Check(owner.Commits==1, "owner still releases after unrelated pointer");

            preview=Create(out owner);
            Touches(Finger(41,TouchPhase.Began));
            preview.OnPointerDown(pointer);
            preview.OnPointerExit(pointer);
            Touches(Finger(41,TouchPhase.Ended));
            preview.OnPointerUp(pointer);
            Check(owner.Commits==0 && !owner.GrenadeAiming,
                "pointer exit still revokes release ownership");

            preview=Create(out owner);
            Touches(Finger(41,TouchPhase.Began));
            preview.OnPointerDown(pointer);
            preview.OnCancel(new BaseEventData());
            Touches(Finger(41,TouchPhase.Ended));
            preview.OnPointerUp(pointer);
            Check(owner.Commits==0 && !owner.GrenadeAiming,
                "explicit cancel still revokes release ownership");

            preview=Create(out owner);
            var mouse=Pointer(-1);
            preview.OnPointerDown(mouse);
            preview.OnPointerUp(mouse);
            Check(owner.Commits==1, "desktop mouse release remains valid");

            preview=Create(out owner);
            preview.OnPointerDown(pointer);
            RectTransformUtility.inside=false;
            preview.OnPointerUp(pointer);
            Check(owner.Commits==0 && !owner.GrenadeAiming,
                "release outside button remains canceled");

            Console.WriteLine("SUMMARY checks="+checks+" failures="+failures);
            return failures==0 ? 0 : 1;
        }
    }
}
"""


def production_class(source: str) -> str:
    start = source.index("    internal sealed class AarisFragTouchPreview")
    brace = source.index("{", start)
    depth = 0
    for pos in range(brace, len(source)):
        if source[pos] == "{":
            depth += 1
        elif source[pos] == "}":
            depth -= 1
            if depth == 0:
                return "namespace Aaris.MapReview {\n" + source[start:pos + 1] + "\n}\n"
    raise ValueError("Production handler class has unbalanced braces")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", required=True, type=pathlib.Path,
                        help="Exact production AarisOfflineTacticalHUD.cs to test")
    args = parser.parse_args()
    compiler = shutil.which("mcs")
    mono = shutil.which("mono")
    if not compiler or not mono:
        print("BLOCKED: this actual-body C# regression requires mcs and mono", file=sys.stderr)
        return 2
    path = pathlib.Path(tempfile.mkdtemp(prefix="aaris-frag-cancel-regression-", dir="/tmp"))
    cs = path / "Program.cs"
    cs.write_text(STUBS + production_class(args.source.read_text()) + HARNESS)
    exe = path / "regression.exe"
    compile_result = subprocess.run([compiler, "-langversion:latest", "-out:" + str(exe), str(cs)],
                                    capture_output=True, text=True)
    (path / "compile.log").write_text(compile_result.stdout + compile_result.stderr)
    print("PRODUCTION_SOURCE=" + str(args.source.resolve()))
    print("ARTIFACTS=" + str(path))
    if compile_result.returncode:
        print(compile_result.stdout + compile_result.stderr)
        return compile_result.returncode
    result = subprocess.run([mono, str(exe)], capture_output=True, text=True)
    (path / "run.log").write_text(result.stdout + result.stderr)
    print(result.stdout + result.stderr, end="")
    return result.returncode


if __name__ == "__main__":
    raise SystemExit(main())
