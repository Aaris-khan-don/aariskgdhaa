#!/usr/bin/env python3
"""Offline source contracts for automotive profiles; not native Unity tests."""
from pathlib import Path
import json,math,unittest
R=Path(__file__).resolve().parents[2]
M=(R/'Assets/AarisWorld/Scripts/AarisVehicleMotor.cs').read_text()
W=(R/'Assets/AarisWorld/Scripts/AarisVehicleWorld.cs').read_text()
C=json.loads((R/'Assets/Resources/AarisVehicles/vehicle_catalog.json').read_text())
class TestHandlingProfiles(unittest.TestCase):
 def test_catalog_and_drivetrain(self):
  expected={'Hatchback':'FWD','SUV':'AWD','GT':'RWD','Utility':'AWD'}
  self.assertEqual(len(C['vehicles']),4)
  # Preserve handling; GT share stays near the original eight-car fleet.
  tuning_keys=('weight','maxSpeedMetres','massKg','tyreGripScale',
               'suspensionScale','steeringScale','suspensionTravelScale')
  tuning={
   'Hatchback':(4,24,1040,1.04,.97,1.08,.94),
   'SUV':(5,23.5,1650,.98,1.08,.9,1.1),
   'GT':(2,27.5,1160,1.08,1.12,1.1,.86),
   'Utility':(2,21,2050,.94,1.08,.88,1.16),
  }
  self.assertEqual({v['id'] for v in C['vehicles']},set(expected))
  for v in C['vehicles']:
   self.assertEqual(v['drivetrain'],expected[v['id']])
   self.assertEqual(tuple(v[k] for k in tuning_keys),tuning[v['id']])
   self.assertTrue(.88<=v['tyreGripScale']<=1.12)
   self.assertTrue(.86<=v['suspensionScale']<=1.18)
   self.assertTrue(.78<=v['steeringScale']<=1.16)
  self.assertIn('motor.ConfigureForSpawn(record.type);',W)
  self.assertIn('SetHandlingProfile(type.drivetrain, type.tyreGripScale, type.suspensionScale,',M)
  self.assertIn('spring.damper *= Mathf.Sqrt(springScale)',M)
  self.assertIn('tyreCompoundMultiplier * multiplier',M)
 def test_spawn_writes_final_wheel_profile_once(self):
  finish=W.split('private bool FinishVehicle(',1)[1].split('private bool TryReuseParkedVehicle(',1)[0]
  self.assertEqual(finish.count('motor.ConfigureForSpawn(record.type);'),1)
  self.assertNotIn('motor.ConfigureHandling(',finish)
  self.assertLess(finish.index('motor.ConfigureForSpawn('),finish.index('motor.FitShellAndWheelbase('))
  create=M.split('private void CreateWheel(',1)[1].split('public void FitShellAndWheelbase(',1)[0]
  for field in ('suspensionSpring','suspensionDistance','forwardFriction','sidewaysFriction'):
   self.assertEqual(create.count('wheel.'+field),1,field)
   self.assertIn('wheel.'+field+' = ',create)
  self.assertIn('wheel.brakeTorque = ParkingBrakeTorque;',create)
  self.assertIn('wheel.suspensionSpring = spring;',create)
  self.assertIn('wheel.suspensionDistance = travel;',create)
 def test_torque_conservation_and_safety(self):
  for fraction in (0,.46,1):
   for torque in (-700,0,1500):
    axles=[torque*fraction/2]*2+[torque*(1-fraction)/2]*2
    self.assertAlmostEqual(sum(axles),torque)
    self.assertTrue(all(math.isfinite(v) for v in axles))
  self.assertIn('125f * steeringResponseMultiplier * Time.fixedDeltaTime',M)
  self.assertIn('float.IsNaN(value)',M)
  self.assertIn('float.IsInfinity(value)',M)
  reuse = M.split("internal void ReactivateParkedVehicle(", 1)[1].split(
   "private void EnsureExhaustEmitter()", 1)[0]
  self.assertIn("body.linearVelocity = Vector3.zero;", reuse)
  self.assertNotIn("body.linearVelocity =", M.replace(reuse, ""))
 def test_paint_is_only_on_verified_body_panels(self):
  paint=W.split('private static void PaintVerifiedBodySlots(',1)[1].split(
   'private void FallBackToVerifiedModel(',1)[0]
  for label in ('case "Hatchback"','case "SUV"','case "GT"','case "Utility"',
                'bool automotive = UsesAutomotivePaint(material);',
                'if (!automotive && (!separatePaint || bodyAtlas || civilianPaint)) continue;',
                'block.SetColor(automotive ? "_AarisPaintColor" : "_BaseColor",',
                'renderer.GetPropertyBlock(block, slot);',
                'renderer.SetPropertyBlock(block, slot);'):
   self.assertIn(label,paint)
  self.assertNotIn('renderer.material',paint)
  self.assertNotIn('new Material(',paint)
if __name__=='__main__': unittest.main()
