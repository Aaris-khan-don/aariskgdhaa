"""Source and integration contract for the five-control Android battle HUD.

This is NOT a Unity editor playmode test. It verifies that the saved Unity
controller is preserved, that exactly five safe-area action controls exist,
that sprint/stance/fire aren't implemented as a competing movement motor,
and that all new C# script GUIDs are checked in.
"""
from __future__ import annotations

import hashlib
import math
import re
import struct
import json
from pathlib import Path
from tree_sitter import Language, Parser
import tree_sitter_c_sharp
import yaml

ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / "Assets/AarisWorld/Scripts"


def text(name: str) -> str:
    return (SCRIPTS / name).read_text(encoding="utf-8")


def anchored_rect(source: str, prefix: str, sized: bool = False):
    """Read authored anchors/offsets; do not assume every control is right-anchored."""
    number = r"(-?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+))f"
    pair = r"new Vector2\(" + number + r",\s*" + number + r"\)"
    expression = prefix + r"\s*" + pair + r",\s*" + pair
    if sized:
        expression += r",\s*" + number
    match = re.search(expression, source)
    assert match, "Missing authored HUD rectangle: " + prefix
    values = tuple(map(float, match.groups()))
    return values[:2], values[2:4], (values[4], values[4]) if sized else (78.0, 78.0)


def bounds(rect, width: float, height: float):
    anchor, offset, size = rect[:3]
    pivot = rect[3] if len(rect) == 4 else (.5, .5)
    x, y = anchor[0] * width + offset[0], anchor[1] * height + offset[1]
    return (x - size[0] * pivot[0], y - size[1] * pivot[1],
            x + size[0] * (1 - pivot[0]), y + size[1] * (1 - pivot[1]))


def overlaps(a, b):
    return max(a[0], b[0]) < min(a[2], b[2]) and max(a[1], b[1]) < min(a[3], b[3])


def tactical_feedback_geometry(source):
    """Read full badge/cue bounds, including the rotating arrow and text children."""
    number = r'(-?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+))f'
    pair = r'new Vector2\(' + number + r',\s*' + number + r'\)'

    def named_rect(prefix):
        match = re.search(prefix + pair + r',\s*' + pair + r',\s*(?:' + pair + r'|Vector2.zero)', source)
        assert match, 'Missing feedback geometry: ' + prefix
        values = tuple(float(v) if v is not None else 0.0 for v in match.groups())
        return values[:2], values[4:6], values[2:4]

    badge = named_rect(r'eliminationBadge = Rect\(safeRoot, "Elimination badge",\s*')
    for member in ('eliminationLabel', 'eliminationCount'):
        child = named_rect(member + r' = Label\(eliminationBadge, "[^"]+",\s*')
        area = bounds(child, *badge[2])
        assert 0 <= area[0] < area[2] <= badge[2][0] and 0 <= area[1] < area[3] <= badge[2][1], (
            'Elimination badge child escapes its reserved rectangle', member, area)
    kill_size = re.search(r'Image kill = Icon\(eliminationBadge, "Elimination symbol",\s*' + pair, source)
    kill_offset = re.search(r'kill.rectTransform.anchoredPosition =\s*' + pair, source)
    assert kill_size and kill_offset
    size, offset = tuple(map(float, kill_size.groups())), tuple(map(float, kill_offset.groups()))
    assert abs(offset[0]) + size[0] / 2 <= badge[2][0] / 2
    assert abs(offset[1]) + size[1] / 2 <= badge[2][1] / 2

    edge_size = re.search(r'edgeSounds\[i\] = Icon\(safeRoot, "Sound edge cue",\s*' + pair, source)
    assert edge_size
    width, height = map(float, edge_size.groups())
    extent = [-width / 2, -height / 2, width / 2, height / 2]
    label = named_rect(r'edgeLabels\[i\] = Label\(edgeSounds\[i\].transform, "[^"]+",\s*')
    label_box = bounds(label, width, height)
    label_box = (label_box[0] - width/2, label_box[1] - height/2,
                 label_box[2] - width/2, label_box[3] - height/2)
    extent = [min(extent[0], label_box[0]), min(extent[1], label_box[1]),
              max(extent[2], label_box[2]), max(extent[3], label_box[3])]
    arrow_size = re.search(r'edgeDirections\[i\] = Icon\(edgeSounds\[i\].transform, "Sound bearing arrow",\s*' + pair, source)
    if arrow_size:
        arrow_offset = re.search(r'edgeDirections\[i\].rectTransform.anchoredPosition =\s*' + pair, source)
        assert arrow_offset
        ax, ay = map(float, arrow_offset.groups())
        aw, ah = map(float, arrow_size.groups())
        # A rotated RectTransform's maximum extent occurs at an intermediate
        # angle. Testing the unrotated chevron alone misses that footprint.
        radius = math.hypot(aw, ah) / 2
        extent = [min(extent[0], ax-radius), min(extent[1], ay-radius),
                  max(extent[2], ax+radius), max(extent[3], ay+radius)]
    strip = re.search(r'new Vector2\(Mathf.Max\(' + number + r', safeSize.x \* ' + number +
                      r' - ' + number + r'\) \+ i \* ' + number + r', ' + number + r'\)', source)
    if strip:
        assert arrow_size, 'A fixed cue slot must retain a real 360-degree bearing arrow'
        assert 'edgeSounds[i].rectTransform.anchorMin = edgeSounds[i].rectTransform.anchorMax = new Vector2(0f, 1f);' in source
        assert 'Quaternion.Euler(0f, 0f, -angle * Mathf.Rad2Deg)' in source, 'Sound arrow must preserve camera-relative bearing handedness'
        assert 'SoundDistanceLabels[(int)sound.Kind * 121 + metres]' in source
        assert 'Mathf.Clamp(Mathf.RoundToInt(Vector3.Distance(listener, sound.Position)), 0, 120)' in source
        draw = source.split('private void DrawSounds(', 1)[1].split('private void DrawMarker(', 1)[0]
        assert 'ToString(' not in draw and 'GetComponents' not in draw and 'FindObject' not in draw
        assert 'PlaceMini(radar, true, sound.Position);' in draw
        projection = text('AarisTacticalAwareness.Map.cs').split('private void PlaceMini(', 1)[1]
        assert 'minimap.WorldToView(position)' in projection and 'local * RadarRadius' in projection
        assert 'RadarRadius - margin' in projection, 'The complete sound glyph must fit within the map lens'
        return badge, tuple(extent), ('strip', *map(float, strip.groups()))
    legacy = re.search(r'direction.x \* Mathf.Max\(' + number + r', safeSize.x \* ' + number +
                       r'\),\s*direction.y \* Mathf.Max\(' + number + r', safeSize.y \* ' + number + r'\)', source)
    assert legacy, 'Unrecognized sound cue placement; extend geometric coverage explicitly'
    return badge, tuple(extent), ('radial', *map(float, legacy.groups()))


def tactical_sound_cue_bounds(geometry, width, height, slot, bearing=0):
    _, extent, placement = geometry
    if placement[0] == 'strip':
        _, minimum, width_ratio, shift, spacing, top = placement
        x, y = max(minimum, width * width_ratio - shift) + slot * spacing, height + top
    else:
        _, min_x, ratio_x, min_y, ratio_y = placement
        angle = math.radians(bearing)
        x = width*.5 + math.sin(angle) * max(min_x, width*ratio_x)
        y = height*.5 + math.cos(angle) * max(min_y, height*ratio_y)
    return x+extent[0], y+extent[1], x+extent[2], y+extent[3]


def read_compass_geometry(source):
    """Extract the production compass policy, including complete label bounds."""
    number = r'(-?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+))f'
    pair = r'new Vector2\(' + number + r',\s*' + number + r'\)'

    def values(pattern, fragment=source):
        match = re.search(pattern, fragment)
        assert match, 'Missing compass geometry: ' + pattern
        return tuple(map(float, match.groups()))

    model = {
        'heading_size': values(r'headingLabel = Label\(compassRoot, "Heading",\s*' + pair + r',\s*' + pair)[2:4],
        'tick_size': values(r'Label\(compassRoot, "Compass bearing",\s*' + pair + r',\s*' + pair)[2:4],
        'icon_size': values(r'Image marker = Icon\(parent, name,\s*' + pair),
        'label_size': values(r'text = Label\(marker.transform, name,\s*' + pair + r',\s*' + pair)[2:4],
        'tick_limit': values(r'Mathf.Abs\(offset\) <= ' + number)[0],
    }
    draw = source.split('private void DrawCompass(', 1)[1].split('private void DrawSounds(', 1)[0]
    model['tick_y'] = values(r'new Vector2\(offset \* (?:compassPixelsPerDegree|[0-9.]+f),\s*' + number, draw)[0]
    root = values(r'compassRoot = Rect\(safeRoot, "Compass",\s*' + pair + r',\s*' + pair + r',\s*' + pair)
    model['root_y'], model['legacy_root_x'] = root[5], root[4]
    model['adaptive'] = 'private void RefreshCompassLayout()' in source
    if not model['adaptive']:
        model['scale'] = values(r'offset \* ' + number, draw)[0]
        marker = source.split('private void DrawMarker(', 1)[1]
        marker = marker.split('private static Sprite SoundSprite', 1)[0].split('private void Build()', 1)[0]
        clamp = values(r'Mathf.Clamp\(bearing, -' + number + r', ' + number + r'\) \* ' + number + r', ' + number, marker)
        model.update(clamp=clamp[1], marker_y=clamp[3], label_y=values(r'text = Label\(marker.transform, name,\s*' + pair + r',\s*' + pair + r',\s*' + pair)[5])
        return model
    layout = source.split('private void RefreshCompassLayout()', 1)[1].split('private void RefreshSafeArea()', 1)[0]
    model['left'] = values(r'float left = ' + number, layout)[0]
    model['minimum_width'], model['right_inset'] = values(r'Mathf.Max\(left \+ ' + number + r', width - ' + number, layout)
    model['max_half'] = values(r'float halfSpan = Mathf.Min\(' + number, layout)[0]
    model['label_allowance'], model['scale_denominator'] = values(r'compassPixelsPerDegree = \(halfSpan - ' + number + r'\) / ' + number, layout)
    model['side_deadband_max'], model['side_deadband_margin'] = values(
        r'compassLabelSideDeadband = Mathf.Min\(' + number + r', Mathf.Max\(0f, halfSpan - ' + number, layout)
    assert 'float center = Mathf.Clamp(width * .5f, left + halfSpan, right - halfSpan);' in layout
    assert 'new Vector2(center - width * .5f, -14f)' in layout
    assert 'new Vector2(halfSpan * 2f, 60f)' in layout
    assert 'if (width <= 0f || width == compassSafeWidth) return;' in layout
    assert 'compassSafeWidth = width;' in layout
    assert 'GetComponent' not in layout and 'FindObject' not in layout
    late = source.split('private void LateUpdate()', 1)[1].split('internal static float RelativeBearing', 1)[0]
    assert late.index('RefreshSafeArea();') < late.index('RefreshCompassLayout();') < late.index('DrawCompass(heading);')
    assert 'offset * compassPixelsPerDegree' in draw
    markers = source.split('private void DrawMarkers(float heading)', 1)[1].split('private void Build()', 1)[0]
    model['exit'], model['enter'] = values(r'compassMarkersSeparated \? ' + number + r' : ' + number, markers)
    model['lower_y'], model['upper_y'], model['marker_y'] = values(r'lowerLane \? ' + number + r' : ' + number + r'\) : ' + number, markers)
    model['side_right'], model['side_left'], model['side_y'], _, model['label_y'] = values(
        r'new Vector2\(labelRight \? ' + number + r' : ' + number + r', ' + number + r'\) : ' + pair, markers)
    model['clamp'] = values(r'float x = Mathf.Clamp\(bearing, -' + number + r', ' + number + r'\) \* compassPixelsPerDegree', markers)[1]
    assert 'Mathf.Clamp(zoneBearing, -89f, 89f) -' in markers and 'Mathf.Clamp(dropBearing, -89f, 89f)) * compassPixelsPerDegree' in markers
    assert re.search(r'compassMarkersSeparated = hasZone && hasAirdrop &&\s*'
                     r'separation < \(compassMarkersSeparated \? 62f : 54f\);', markers), (
        'Compass split must use actual visibility and stable displayed-distance thresholds')
    assert 'new Vector2(x, y)' in markers and 'SetPosition(label.rectTransform' in markers
    assert 'DrawMarker(zoneMarker, radarZone, zoneMarkerLabel, zonePosition, hasZone, zoneBearing, false, ref zoneLabelRight);' in markers
    assert 'DrawMarker(airdropMarker, radarAirdrop, airdropMarkerLabel, airdropPosition, hasAirdrop, dropBearing, true, ref airdropLabelRight);' in markers
    assert 'compassMarkersSeparated = false;' in source.split('private void ClearTransient()', 1)[1].split('private void LateUpdate()', 1)[0]
    assert 'zoneLabelRight = airdropLabelRight = false;' in source.split('private void ClearTransient()', 1)[1].split('private void LateUpdate()', 1)[0]
    assert 'bool wasSeparated = compassMarkersSeparated;' in markers
    assert 'if (!compassMarkersSeparated) zoneLabelRight = airdropLabelRight = false;' in markers
    assert re.search(r'else if \(!wasSeparated\)\s*\{\s*zoneLabelRight = zoneBearing < 0f;\s*'
                     r'airdropLabelRight = dropBearing < 0f;', markers)
    assert 'if (x < -compassLabelSideDeadband) labelRight = true;' in markers
    assert 'else if (x > compassLabelSideDeadband) labelRight = false;' in markers
    assert 'out zoneMarkerLabel' in source and 'out airdropMarkerLabel' in source
    assert 'GetComponent' not in markers and 'ToString(' not in markers and '.text =' not in markers
    assert model['enter'] >= model['label_size'][0] + 4 and model['exit'] > model['enter']
    assert model['label_allowance'] >= model['label_size'][0] / 2
    assert model['side_deadband_margin'] >= max(abs(model['side_left']),abs(model['side_right'])) + model['label_size'][0]/2 + 1
    assert model['side_deadband_max'] > 0
    return model


def compass_band(model, width):
    if not model['adaptive']:
        return width*.5 + model['legacy_root_x'], 190.0, model['scale']
    right = max(model['left'] + model['minimum_width'], width - model['right_inset'])
    half = min(model['max_half'], (right-model['left'])*.5)
    center = max(model['left']+half, min(width*.5, right-half))
    return center, half, (half-model['label_allowance']) / model['scale_denominator']


def compass_split_state(model, separated, distance, zone=True, drop=True):
    return model['adaptive'] and zone and drop and distance < (model['exit'] if separated else model['enter'])


def compass_label_side(model, previously_right, x, half_span):
    deadband = min(model['side_deadband_max'], max(0, half_span-model['side_deadband_margin']))
    if x < -deadband: return True
    if x > deadband: return False
    return previously_right


def check_compass_side_hysteresis(model, half_span):
    deadband = min(model['side_deadband_max'], max(0, half_span-model['side_deadband_margin']))
    assert deadband > .01
    for initial in (False,True):
        side = initial
        for x in (-.01,.01,-.01,.01,0,-.01,.01):
            side = compass_label_side(model,side,x,half_span)
            assert side == initial, 'Compass label jumps across the heading inside its deadband'
    sequence = (-deadband-.01,-.01,.01,-.01,deadband,deadband+.01,.01,-.01,-deadband,-deadband-.01)
    side=False;states=[]
    for x in sequence:
        side=compass_label_side(model,side,x,half_span);states.append(side)
    assert states == [True,True,True,True,True,False,False,False,False,True], ('Label-side hysteresis',states)
    extreme = (half_span-model['label_allowance'])*model['clamp']/model['scale_denominator']
    for initial in (False,True):
        for x in (-extreme,-deadband-.01,-deadband,-.01,0,.01,deadband,deadband+.01,extreme):
            side=compass_label_side(model,initial,x,half_span)
            center=x+(model['side_right'] if side else model['side_left'])
            assert -half_span <= center-model['label_size'][0]/2
            assert center+model['label_size'][0]/2 <= half_span, 'Retained compass side escapes reserved band'
    return {'half_span':half_span,'deadband':deadband,'jitter_stable_for_either_side':True,
            'threshold_positions':list(sequence),'threshold_states':states,'complete_label_bounds_inside_band':True}


def compass_graphic_rectangles(model, width, height, heading, zone_bearing, drop_bearing,
                               zone=True, drop=True, previously_split=False, previous_label_sides=(False,False)):
    center, half, scale = compass_band(model, width)
    cy = height + model['root_y']
    def box(x, y, size):
        return x-size[0]/2, y-size[1]/2, x+size[0]/2, y+size[1]/2
    result = [('Compass heading', box(center, cy, model['heading_size']))]
    middle = round(heading / 30)
    for i in range(7):
        bearing = ((middle+i-3) % 12)*30
        offset = (bearing-heading+180) % 360 - 180
        if abs(offset) <= model['tick_limit']:
            result.append(('Compass tick '+str(i), box(center+offset*scale, cy+model['tick_y'], model['tick_size'])))
    zone_x = max(-model['clamp'], min(model['clamp'], zone_bearing))*scale
    drop_x = max(-model['clamp'], min(model['clamp'], drop_bearing))*scale
    split = compass_split_state(model, previously_split, abs(zone_x-drop_x), zone, drop)
    for index,(name, x, active, lower) in enumerate([('ZONE',zone_x,zone,False),('DROP',drop_x,drop,True)]):
        if not active:continue
        y = (model['lower_y'] if lower else model['upper_y']) if split else model['marker_y']
        side_right = compass_label_side(model, previous_label_sides[index] if previously_split else x < 0, x, half) if split else False
        label_x = (model['side_right'] if side_right else model['side_left']) if split else 0
        label_y = model['side_y'] if split else model['label_y']
        result.append((name+' icon', box(center+x,cy+y,model['icon_size'])))
        result.append((name+' label', box(center+x+label_x,cy+y+label_y,model['label_size'])))
    return result, split


def compass_graphic_envelope(model, width, height):
    center, half, _ = compass_band(model, width)
    marker_bottom = model['marker_y'] + model['label_y'] - model['label_size'][1]/2
    if model['adaptive']:
        marker_bottom = min(marker_bottom, model['lower_y'] + model['side_y'] - model['label_size'][1]/2)
    return (center-half, height+model['root_y']+marker_bottom,
            center+half, height+model['root_y']+model['heading_size'][1]/2)


def check_compass_viewport(model, width, height, blockers):
    cases = [(bearing,bearing,True,True) for bearing in range(-180,181,30)]
    cases += [(135,160,True,True),(-135,-160,True,True),(-70,70,True,True),
              (37,49,True,True),(0,0,True,False),(0,0,False,True)]
    center, half, _ = compass_band(model, width)
    for heading in range(0,360,30):
        for zone, drop, has_zone, has_drop in cases:
            rectangles, _ = compass_graphic_rectangles(model,width,height,heading,zone,drop,has_zone,has_drop)
            for i,(name,area) in enumerate(rectangles):
                assert 0 <= area[0] < area[2] <= width and 0 <= area[1] < area[3] <= height, ('Compass outside safe area',name,area)
                if model['adaptive']:
                    assert center-half <= area[0] <= area[2] <= center+half, ('Compass graphic escapes reserved band',name,area)
                for other,occupied in blockers + rectangles[i+1:]:
                    assert not overlaps(area,occupied), ('Compass collision',heading,zone,drop,name,other,area,occupied)
    if model['adaptive']:
        check_compass_side_hysteresis(model,half)
        check_compass_side_hysteresis(model,model['minimum_width']*.5)
        state=False
        observed=[]
        for distance in (53,58,62,58,53):
            state=compass_split_state(model,state,distance);observed.append(state)
        assert observed==[True,True,False,False,True], ('Compass hysteresis',observed)
        assert not compass_split_state(model,True,0,False,True)
        assert not compass_split_state(model,True,0,True,False)


def check_tactical_overlay_clearance(motor, hud, tactical, awareness, weapon_hud, director, hp_rect, radar_rect):
    """Check actual authored rects; native font/layout and images are separate gates."""
    number = r'(-?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+))f'
    pair = r'new Vector2\(' + number + r',\s*' + number + r'\)'

    def assigned(fragment, member, default=None):
        match = re.search(re.escape(member) + r'\s*=\s*' + pair, fragment)
        if match:
            return tuple(map(float, match.groups()))
        match = re.search(re.escape(member) + r'\s*=\s*Vector2\.(one|zero)', fragment)
        if match:
            return (1.0, 1.0) if match.group(1) == 'one' else (0.0, 0.0)
        assert default is not None, 'Missing authored rectangle field: ' + member
        return default

    def assigned_rect(fragment):
        return (assigned(fragment, 'rect.anchorMin = rect.anchorMax'),
                assigned(fragment, 'rect.anchoredPosition'), assigned(fragment, 'rect.sizeDelta'),
                assigned(fragment, 'rect.pivot', (.5, .5)))

    nearby_source = weapon_hud.split('private void AddNearbyGunHint()', 1)[1].split(
        'private void RefreshNearbyGunHint()', 1)[0]
    hint = assigned_rect(nearby_source)
    assert 'hint.transform.SetParent(safeRoot, false);' in nearby_source
    assert 'nearbyGunHint.raycastTarget = false;' in nearby_source
    status_source = director.split('private void CreateStatus()', 1)[1].split('private void CreateBoundary()', 1)[0]
    status = assigned_rect(status_source)
    assert 'labelRoot.transform.SetParent(statusSafeRoot, false);' in status_source
    assert 'scaler.matchWidthOrHeight = .5f;' in status_source
    refresh = director.split('private void RefreshStatus(float elapsed)', 1)[1].split('private static bool TryAcquireAimFallback', 1)[0]
    assert refresh.index('RefreshStatusSafeArea();') < refresh.index('shownStatus.HasValue')
    assert not re.search(r'Append\("[^"\n]*\\n', refresh), 'Match state must remain one compact row'
    assert 'Screen.safeArea' in director.split('private void RefreshStatusSafeArea()', 1)[1].split('private void CreateStatus()', 1)[0]

    button_size_source = weapon_hud.split('private void Add(string label,', 1)[1].split('private void CreateAmmoCounter()', 1)[0]
    weapon_size = assigned(button_size_source, 'rect.sizeDelta')
    weapons = [(label, ((1.0, 1.0), (float(x), float(y)), weapon_size))
               for label, x, y in re.findall(r'Add\("(ADS|PICK|DROP|RELOAD|SWAP|FIST)",\s*' + pair, weapon_hud)]
    assert len(weapons) == 6
    controls = [(name, anchored_rect(hud, r'Add\(Action\.' + name + ',', sized=True))
                for name in ('Sprint', 'Fire', 'Jump', 'Crouch', 'Prone')]
    controls += [(name, anchored_rect(tactical, prefix)) for name, prefix in (
        ('Medkit', r'medicalText = CreateAction\("Medkit",'),
        ('Gloo', r'wallLabel = CreateAction\("Gloo Wall",'),
        ('Frag', r'grenadeLabel = CreateAction\("Frag Grenade",'),
        ('Helmet', r'helmetText = CreateAction\("Helmet durability",'))]
    feed = re.search(r'feedRows\[i\] = Rect\(safeRoot, "Elimination feed row",\s*' + pair +
                     r',\s*' + pair + r',\s*new Vector2\(' + number + r',\s*' + number +
                     r'\s*-\s*i\s*\*\s*' + number + r'\)\);', awareness)
    assert feed, 'Missing three-row kill-feed geometry'
    feed_values = tuple(map(float, feed.groups()))
    feeds = [(feed_values[:2], (feed_values[4], feed_values[5] - i * feed_values[6]), feed_values[2:4])
             for i in range(3)]
    adaptive = None
    if 'private void RefreshFeedLayout()' in awareness:
        feed_layout = awareness.split('private void RefreshFeedLayout()', 1)[1].split(
            'private void RefreshSafeArea()', 1)[0]
        top = re.search(r'float top = Mathf.Max\(' + number + r', height \* ' + number +
                        r' \+ ' + number + r'\);', feed_layout)
        position = re.search(r'feedRows\[i\].anchoredPosition = new Vector2\(' + number +
                             r', -top - i \* ' + number + r'\);', feed_layout)
        assert top and position, 'Missing responsive feed geometry'
        assert 'float height = safeRoot.rect.height;' in feed_layout
        assert 'if (height <= 0f || height == feedSafeHeight) return;' in feed_layout
        assert 'feedSafeHeight = height;' in feed_layout
        late_update = awareness.split('private void LateUpdate()', 1)[1].split(
            'internal static float RelativeBearing', 1)[0]
        assert late_update.index('RefreshSafeArea();') < late_update.index('RefreshFeedLayout();')
        adaptive = tuple(map(float, top.groups() + position.groups()))
    # Bound the actual children too: a tiny row rect must not conceal an
    # overflowing killer/victim text from the clearance checks.
    for member, label in (('feedKillers', 'Killer'), ('feedKinds', 'Confirmed cause'), ('feedVictims', 'Victim')):
        child = re.search(member + r'\[i\] = Label\(feedRows\[i\], "' + label + r'",\s*' + pair +
                          r',\s*' + pair + r',\s*(?:' + pair + r'|Vector2.zero)', awareness)
        assert child, label
        values = tuple(float(x) if x is not None else 0.0 for x in child.groups())
        assert abs(values[4]) + values[2] / 2 <= feed_values[2] / 2
        assert abs(values[5]) + values[3] / 2 <= feed_values[3] / 2

    # The joystick's public HUD rect follows the original motor's IMGUI
    # screen scale, which differs from the canvas scale on wide phones.
    assert 'left + 88f, bottom - 90f' in motor and 'Vector2.one * (152f * scale)' in hud
    feedback_geometry = tactical_feedback_geometry(awareness)
    compass_model = read_compass_geometry(awareness)
    for width, height, side_insets, top_insets in (
        (960, 540, 0, 0), (1280, 960, 0, 0), (1920, 1080, 96, 0),
        (2400, 1080, 160, 24), (2560, 1440, 80, 32),
    ):
        scale = math.sqrt(width / 960.0 * height / 540.0)
        sw, sh = (width - side_insets) / scale, (height - top_insets) / scale
        actual_feeds = feeds
        if adaptive is not None:
            top = max(adaptive[0], sh * adaptive[1] + adaptive[2])
            actual_feeds = [(feed_values[:2], (adaptive[3], -top - i * adaptive[4]), feed_values[2:4])
                            for i in range(3)]
        stick_scale = max(.5, min(3.0, width / 960.0, height / 540.0)) / scale
        stick = ((100-76)*stick_scale, (102-76)*stick_scale,
                 (100+76)*stick_scale, (102+76)*stick_scale)
        blockers = [(name, bounds(rect, sw, sh)) for name, rect in controls + weapons]
        blockers += [('HP', bounds(hp_rect, sw, sh)), ('Radar', bounds(radar_rect, sw, sh)),
                     ('Joystick', stick), ('Aim/damage', (sw*.5-102, sh*.5-102, sw*.5+102, sh*.5+102))]
        compass = [('Compass graphics', compass_graphic_envelope(compass_model,sw,sh))]
        overlays = [('Nearby loot', bounds(hint, sw, sh)), ('Match state', bounds(status, sw, sh))]
        overlays += [('Kill feed ' + str(i), bounds(rect, sw, sh)) for i, rect in enumerate(actual_feeds)]
        overlays += [('Elimination badge', bounds(feedback_geometry[0], sw, sh))]
        # The complete arrow rotation envelope is tested, not just one
        # screenshot's bearing. Legacy placement is also interpreted so a
        # regression fails on its actual collision with touch controls.
        if feedback_geometry[2][0] == 'strip':
            overlays += [('Sound cue ' + str(i), tactical_sound_cue_bounds(feedback_geometry, sw, sh, i))
                         for i in range(3)]
        else:
            for bearing in range(360):
                area = tactical_sound_cue_bounds(feedback_geometry, sw, sh, 0, bearing)
                for other, occupied in blockers + compass + overlays:
                    assert not overlaps(area, occupied), (width, height, 'Sound cue', bearing, other, area, occupied)
        check_compass_viewport(compass_model,sw,sh,blockers+overlays)
        for label, area in overlays:
            assert 0 <= area[0] < area[2] <= sw and 0 <= area[1] < area[3] <= sh, (width, height, label, 'outside safe area')
            for other, occupied in blockers + compass:
                assert not overlaps(area, occupied), (width, height, label, other, area, occupied)
        for i, (label, area) in enumerate(overlays):
            for other, occupied in overlays[i+1:]:
                assert not overlaps(area, occupied), (width, height, label, other)
    print('PASS: actual loot/status/feed/badge/sound-cue geometry clears compass, controls and aim in five safe-area viewports')


def check() -> None:
    filenames = (
        "AarisThirdPersonPlayer.cs",
        "AarisBattleActions.cs",
        "AarisBattleHUD.cs",
        "AarisHudButton.cs",
        "AarisEquippedGun.cs",
        "AarisHudGlyphs.cs",
        "AarisCharacterVisual.cs",
        "AarisTacticalAwareness.Map.cs",
        "AarisMapZoneGraphic.cs",
    )
    parser = Parser(Language(tree_sitter_c_sharp.language()))
    guids = set()
    for name in filenames:
        content = (SCRIPTS / name).read_bytes()
        assert not parser.parse(content).root_node.has_error, f"Invalid C# syntax: {name}"
        meta = SCRIPTS / (name + ".meta")
        assert meta.exists(), f"Missing Unity asset GUID for {name}"
        header = yaml.safe_load(meta.read_text(encoding="utf-8"))
        guid = header["guid"]
        assert re.fullmatch(r"[0-9a-f]{32}", guid), f"Invalid GUID on {name}"
        assert guid not in guids, f"Duplicate GUID on {name}"
        guids.add(guid)

    motor = text("AarisThirdPersonPlayer.cs")
    state = text("AarisBattleActions.cs")
    hud = text("AarisBattleHUD.cs")
    glyph = text("AarisHudGlyphs.cs")
    button = text("AarisHudButton.cs")
    gun = text("AarisEquippedGun.cs")
    visual = text("AarisCharacterVisual.cs")

    controls = re.findall(r"^\s+Add\(Action\.(\w+),", hud, flags=re.MULTILINE)
    assert controls == ["Sprint", "Fire", "Jump", "Crouch", "Prone"], controls
    assert len(set(controls)) == 5
    assert "Screen.safeArea" in hud and "CanvasScaler.ScaleMode.ScaleWithScreenSize" in hud
    assert '"FIRE", "JUMP", "CROUCH", "LIE DOWN", "SPRINT"' in hud
    assert "OnPointerDown" in button and "OnPointerUp" in button
    # Android may pause while a Fire/Jump pointer is held without delivering
    # another pointer-up event. No stale finger may lock the next press.
    for fragment in (
        "private void OnApplicationPause(bool paused)",
        "if (paused) Release();",
        "private void OnApplicationFocus(bool focused)",
        "if (!focused) Release();",
        "private void OnDisable() => Release();",
        "heldPointers.Clear();",
        "if (owner != null) owner.Up(kind);",
    ):
        assert fragment in button, "Missing held-touch interruption cleanup: " + fragment
    assert "SetFireHeld(false)" in hud and "CapturesScreenPosition" in hud
    # Lost touch snapshots must be reconciled without cancelling surviving
    # fingers, and desktop right-click look must never press HUD actions.
    for fragment in (
        "eventData.button != PointerEventData.InputButton.Left",
        "currentInputModule is StandaloneInputModule",
        "if (heldPointers.Count == 0) return;",
        "if (!IsPointerPhysicallyHeld(pointerId))",
        "ReleasePointer(stalePointers[i]);",
        "touch.fingerId == pointerId",
        "touch.phase != TouchPhase.Ended",
        "touch.phase != TouchPhase.Canceled",
        "Input.GetMouseButton(0)",
        "if (!heldPointers.Remove(pointerId)) return;",
        "if (pointerId == aimPointerId)",
        "if (heldPointers.Count == 0 && owner != null) owner.Up(kind);",
    ):
        assert fragment in button, "Missing orphaned-pointer recovery: " + fragment

    # The HUD forwards Fire-button drag to the player's ONLY look motor.
    # Without this exact player method Unity fails compilation (CS1061),
    # even when tree-sitter accepts every individual C# source file.
    assert "player.ForwardLookDelta(pixels);" in hud
    assert "owner.ForwardLookDelta(eventData.delta);" in button
    # Claw controls: holding Jump and Fire simultaneously must NEVER add
    # two camera drags. The Fire thumb is allowed to aim; the Jump thumb
    # only requests a buffered jump. An independent look finger still wins.
    jump_drag = button.split("public void OnDrag(PointerEventData eventData)", 1)[1].split(
        "public void OnPointerUp(", 1)[0]
    assert "if (kind == AarisBattleHUD.Action.Fire)" in jump_drag
    assert "kind == AarisBattleHUD.Action.Jump" not in jump_drag
    assert jump_drag.count("owner.ForwardLookDelta(eventData.delta);") == 1
    assert "public void ForwardLookDelta(Vector2 pixels)" in motor
    forwarded = motor.split("public void ForwardLookDelta(Vector2 pixels)", 1)[1]
    forwarded = forwarded.split("private void ReadInput()", 1)[0]
    assert "if (!isActiveAndEnabled" in forwarded
    assert "if (lookFinger >= 0) return;" in forwarded
    assert forwarded.index("if (lookFinger >= 0) return;") < forwarded.index("Look(pixels);")
    assert "Look(pixels);" in forwarded
    assert "standaloneInputModule" not in hud  # Do not rely on arbitrary user-provided code.
    # Disabling the HUD releases held fire/jump and clears the singleton.
    # Re-enabling the same Canvas must restore pointer capture and refresh
    # safe-area anchors without constructing a second set of controls.
    on_enable = hud[hud.index("private void OnEnable()"):
                    hud.index("private void OnDisable()")]
    on_disable = hud[hud.index("private void OnDisable()"):]
    assert "if (canvas == null || (instance != null && instance != this)) return;" in on_enable
    assert "instance = this;" in on_enable
    assert "UpdateSafeArea(true);" in on_enable
    assert "ReleaseAllPointers();" in on_disable
    assert "if (instance == this) instance = null;" in on_disable
    assert hud.count("Add(Action.") == 5
    # Tactical Canvas sorts above the core Fire Canvas. Its Medkit Image
    # must not raycast across Fire or Gloo, even in compressed aspect ratios.
    tactical = text("AarisOfflineTacticalHUD.cs")
    fire = anchored_rect(hud, r'Add\(Action\.Fire,', sized=True)
    sprint = anchored_rect(hud, r'Add\(Action\.Sprint,', sized=True)
    medkit = anchored_rect(tactical, r'medicalText = CreateAction\("Medkit",')
    gloo = anchored_rect(tactical, r'wallLabel = CreateAction\("Gloo Wall",')
    helmet = anchored_rect(tactical, r'helmetText = CreateAction\("Helmet durability",')
    awareness = text("AarisTacticalAwareness.cs")
    maps = text("AarisTacticalAwareness.Map.cs")
    vehicle = text("AarisVehicleHUD.cs")
    # A custom Graphic must create its native renderer before OnEnable.
    # A lazy base-class getter is insufficient: the actual native capture
    # found all five arc/ring components active but no CanvasRenderer.
    assert re.search(r'\[RequireComponent\(typeof\(CanvasRenderer\)\)\]\s*'
                     r'internal sealed class AarisTacticalArcGraphic\s*:\s*MaskableGraphic', awareness), (
        'Damage arc construction must require its native CanvasRenderer')
    feedback = text("AarisCombatFeedbackHUD.cs")
    number = r'(-?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+))f'
    pair = r'new Vector2\(' + number + r',\s*' + number + r'\)'
    hp = re.search(r'"HP background",\s*' + pair + r',\s*' + pair + r',\s*' + pair, feedback)
    assert hp
    hp_values = tuple(map(float, hp.groups()))
    hp_rect = hp_values[:2], hp_values[4:6], hp_values[2:4]
    radar = re.search(r'radarRoot = Rect\(safeRoot, "Sound radar 120 metres",\s*' + pair +
                      r',\s*' + pair + r',\s*' + pair, awareness)
    assert radar
    radar_values = tuple(map(float, radar.groups()))
    radar_rect = radar_values[:2], radar_values[4:6], radar_values[2:4]
    # Complete tick/marker text bounds use the production reserved compass
    # band and both marker lanes, including same-edge clamp collisions.
    assert 'new Vector2(0f, -14f)' in awareness
    compass_model = read_compass_geometry(awareness)
    assert compass_model['adaptive'], 'Compass must reserve full icon/text bounds before ADS'
    map_hit = re.search(r'mapButton = Rect\(radarRoot, "Open map", Vector2.one \* .5f, ' + pair + r', ' + pair, maps)
    bag_hit = re.search(r'bagButton = PanelButton\(safeRoot, "BAG", Vector2.one, ' + pair + r',\s*' + pair, maps)
    drive_size = re.search(r'rect.sizeDelta = ' + pair, vehicle)
    drive_offset = re.search(r'driveBounds.anchoredPosition = driving \? ' + pair + r' : ' + pair, vehicle)
    armor_dimensions = re.search(r'plate.rectTransform.sizeDelta = ' + pair, tactical)
    assert map_hit and bag_hit and drive_size and drive_offset and armor_dimensions
    map_size_x, map_size_y, map_offset_x, map_offset_y = map(float, map_hit.groups())
    bag_size_x, bag_size_y, bag_offset_x, bag_offset_y = map(float, bag_hit.groups())
    drive = ((0.0, 0.0), tuple(map(float, drive_offset.groups()[2:])), tuple(map(float, drive_size.groups())))
    helmet = (*helmet[:2], tuple(map(float, armor_dimensions.groups())))
    assert 'width < 880f ? -167f : -137f' in awareness
    for width, height, side_insets, top_insets in (
        (960, 540, 0, 0), (1280, 960, 0, 0), (1920, 1080, 96, 0),
        (2400, 1080, 160, 24), (2560, 1440, 80, 32),
    ):
        scale = math.sqrt(width / 960.0 * height / 540.0)
        safe_width, safe_height = (width - side_insets) / scale, (height - top_insets) / scale
        touch = bounds(medkit, safe_width, safe_height)
        for label, rect in (("Fire", fire), ("Gloo", gloo), ("Sprint", sprint), ("Helmet", helmet)):
            assert not overlaps(touch, bounds(rect, safe_width, safe_height)), (width, height, "Medkit", label)
        compass = compass_graphic_envelope(compass_model,safe_width,safe_height)
        map_area = (radar_rect[0], (radar_rect[1][0] + map_offset_x, radar_rect[1][1] + map_offset_y),
                    (map_size_x, map_size_y))
        radar_with_label = bounds(map_area, safe_width, safe_height)
        assert 0 <= radar_with_label[0] < radar_with_label[2] <= safe_width
        assert 0 <= radar_with_label[1] < radar_with_label[3] <= safe_height
        health_bounds = bounds(hp_rect, safe_width, safe_height)
        for label, area in (("HP", health_bounds), ("Medkit", touch),
                            ("Helmet", bounds(helmet, safe_width, safe_height))):
            assert not overlaps(area, compass), (width, height, label, "Compass")
            assert not overlaps(area, radar_with_label), (width, height, label, "Sound radar")
        assert not overlaps(touch, health_bounds), (width, height, "Medkit", "HP")
        sprint_bounds = bounds(sprint, safe_width, safe_height)
        assert health_bounds[0] - sprint_bounds[2] >= 8.0, (width, height, "HP", "Sprint")
        assert not overlaps(bounds(helmet, safe_width, safe_height), sprint_bounds), (width, height, "Armor plate", "Sprint")
        assert 0 <= touch[0] < touch[2] <= safe_width and 0 <= touch[1] < touch[3] <= safe_height
        bag_y = -167.0 if safe_width < 880 else bag_offset_y
        bag = bounds(((1.0, 1.0), (bag_offset_x, bag_y), (bag_size_x, bag_size_y)), safe_width, safe_height)
        assert not overlaps(bag, bounds(fire, safe_width, safe_height))
        assert not overlaps(bag, compass)
        drive_area = bounds(drive, safe_width, safe_height)
        stick_scale = max(.5, min(3.0, width / 960.0, height / 540.0)) / scale
        assert drive_area[0] > (100 + 110) * stick_scale, (width, height, "DRIVE", "movement touch")
        assert not overlaps(drive_area, sprint_bounds)
    assert "canvas.sortingOrder = 200;" in tactical
    assert "canvas.sortingOrder = 180;" in hud


    # The optional ADS/PICK/DROP/RELOAD canvas has its own touch-capture
    # singleton. A disable/re-enable cycle must restore it too, otherwise
    # touches on those controls leak into camera movement.
    weapon_hud = text("AarisWeaponHUD.cs")
    check_tactical_overlay_clearance(motor, hud, tactical, awareness, weapon_hud,
                                     text("AarisOfflineBRDirector.cs"), hp_rect, radar_rect)
    weapon_enable = weapon_hud[weapon_hud.index("private void OnEnable()"):
                               weapon_hud.index("private void OnDisable()")]
    weapon_disable = weapon_hud[weapon_hud.index("private void OnDisable()"):]
    assert "if (canvas == null || (instance != null && instance != this)) return;" in weapon_enable
    assert "instance = this;" in weapon_enable
    assert "UpdateArea(true);" in weapon_enable
    assert "if (instance == this) instance = null;" in weapon_disable
    assert "RectTransformUtility.RectangleContainsScreenPoint" in weapon_hud


    # A single CharacterController is moved by the original, terrain-checked
    # saved player script. Movement or gravity can never be applied twice.
    assert motor.count("controller.Move(") == 1
    assert "controller.Move(" not in state and "controller.Move(" not in hud
    assert "SafeFooting(candidate)" in motor and "Mathf.Abs(candidate.x) > 975f" in motor
    assert "followCamera" in motor and "AarisBattleHUD.CapturesScreenPosition" in motor
    assert "RequestJump()" in motor and "CancelAutoSprint()" in motor
    assert "horizontalVelocity = Vector3.MoveTowards" in motor
    assert "if (running && intent.sqrMagnitude < 0.04f) intent = Vector2.up;" in motor

    # Assert each actual field, not an unrelated occurrence of its literal.
    # Authoritative offline BR pacing matches the reviewed movement profile.
    expected_speeds = {
        "unarmedSprintSpeed": "6.5",
        "armedSprintSpeed": "5.7",
        "walkSpeed": "4.2",
        "crouchMoveSpeed": "2.4",
        "proneMoveSpeed": "1.1",
        "combatMoveSpeed": "2.0",
    }
    for field, value in expected_speeds.items():
        assert re.search(rf"\b{field}\s*=\s*{value}f\b", motor), (
            f"movement setting changed: {field} != {value} m/s"
        )
    assert "horizontalBraking" in motor and "normalCameraFov" in motor
    assert "Debug.isDebugBuild" in motor, "Release APK must hide saved debugging buttons"

    # Collider width stays compatible with the saved radius of 0.28m.
    assert "Standing, Crouching, Prone" in state
    assert "crouchHeight = 1.14f" in state and "proneHeight = 0.62f" in state
    assert "capsule.radius * 2f" in state and "HasRoomAbove" in state
    assert "Physics.OverlapCapsuleNonAlloc" in state
    assert "TrySetStance(PlayerStance.Standing)" in state
    assert "OverlapSphereNonAlloc" in state and "equippedGun.TryFire" in state
    # EventSystem runs after the combat Update execution order. On a low-FPS
    # device a Down/Up pair can arrive before its next Update; shoot once at
    # the actual press edge while retaining the held auto-fire path.
    press = state[state.index("public void SetFireHeld(bool held)"):
                  state.index("public bool ToggleCrouch()")]
    combat_update = state[state.index("private void Update()"):
                          state.index("private void Punch()")]
    assert "bool newPress = held && !fireHeld;" in press
    # A released semi-auto trigger must stay queued briefly when the prior
    # shot's cooldown outlasts a very short tap. Automatic and unarmed
    # releases still stop immediately.
    assert "if (!held && (!IsArmed || equippedGun.Automatic))" in press
    assert "fireBufferUntil = Time.time + SemiTapBufferSeconds;" in press
    assert "private const float SemiTapBufferSeconds = 0.16f;" in state
    assert "if (!newPress) return;" in press
    assert "Time.time < nextAttack) return;" in press
    assert "if (IsArmed) ShootEquippedWeapon();" in press
    assert "else QueuePunch();" in press
    assert "ShootEquippedWeapon();" in press
    assert "QueuePunch();" in combat_update
    assert combat_update.count("lastPunchTime = Time.time;") == 1
    assert "bool bufferedSemi = IsArmed && !equippedGun.Automatic &&" in combat_update
    assert "semiShotQueued && Time.time <= fireBufferUntil;" in combat_update
    assert "if ((!fireHeld && !bufferedSemi) || Time.time < nextAttack) return;" in combat_update
    assert "if (!equippedGun.Automatic && !bufferedSemi) return;" in combat_update
    # Consume the trigger edge only when TryFire actually succeeds.
    assert combat_update.index("if (equippedGun.TryFire(motor.AimCamera, gameObject))") < combat_update.index("semiShotQueued = false;")
    assert "fireBufferUntil = 0f;" in combat_update
    assert "ShootEquippedWeapon();" in combat_update
    assert combat_update.count("equippedGun.TryFire(motor.AimCamera, gameObject)") == 1
    # Per-shot GetComponent costs must not scale with weapon fire rate.
    assert "if (cachedOwner != owner)" in gun
    assert gun.count("owner.GetComponent<AarisBattleActions>()") == 1
    assert gun.count("owner.GetComponent<AarisThirdPersonPlayer>()") == 1
    assert "cachedMotor.ApplyWeaponRecoil" in gun
    assert "AarisPhysicsHitBuffer.Raycast" in gun
    assert "IAarisDamageable" in gun
    assert "Animator.applyRootMotion = false" not in state
    assert "animator.applyRootMotion = false" in visual
    assert 'FindClip("crouch", "crouch")' in visual and "LastPunchTime" in visual
    # Twelve normalized locomotion inputs cover walk/run/sprint,
    # crouch, genuine prone/crawl and jump stages. Punch, shoot and
    # weapon ready are upper-body masked (never a second motion motor).
    assert "AnimationMixerPlayable.Create(graph, 12)" in visual
    assert 'FindClip("sprint", "sprint")' in visual
    assert 'FindClip("prone", "prone")' in visual
    assert 'FindClip("crawl", "crawl")' in visual
    assert "float stanceScale = stanceTotal > 1f ? pose / stanceTotal : 1f;" in visual
    assert "weaponUpperMixer = AnimationMixerPlayable.Create(graph, 3)" in visual
    assert "AnimationLayerMixerPlayable.Create(graph, 2)" in visual
    assert "SetLayerMaskFromAvatarMask(1, upperBodyMask)" in visual
    assert "LastJumpStartedTime" in motor and "LastLandingTime" in motor
    assert "jumpStartPlayable" in visual and "jumpLandPlayable" in visual
    assert 'FindClip("crouch_walk", "crouch")' in visual
    assert 'FindClip("punch", "punch")' in visual
    assert 'FindClip("shoot", "shoot")' in visual
    source = json.loads((ROOT / "Assets/Resources/AarisCharacters/Primary/Animations/clip-sources.json")
                        .read_text(encoding="utf-8"))
    # The original Quaternius animation manifest retains only the clips still
    # sourced from that package. All replacement motion clips use the reviewed
    # CC0 KayKit manifest and unchanged local .fbx/.meta GUID pairs.
    for clip, action_name in {
        "jump": "Jump_Loop",
        "jump_start": "Jump_Start",
        "jump_land": "Jump_Land",
        "shoot": "Pistol_Shoot",
    }.items():
        assert action_name in source[clip]["source_action"], (clip, source[clip])
    kaykit = json.loads((ROOT / "Assets/Resources/AarisCharacters/Primary/Animations/kaykit-clip-sources.json")
                        .read_text(encoding="utf-8"))
    assert kaykit["license"] == "CC0-1.0"
    assert "CC0" in (ROOT / "Assets/Resources/AarisCharacters/Primary/LICENSE-KAYKIT-ANIMATIONS.txt").read_text()
    required = {
        "walk": "Walking_A",
        "run": "Running_A",
        "crouch": "Crouching",
        "crouch_walk": "Crouching",
        "prone": "Crawling",
        "crawl": "Crawling",
        "punch": "Melee_Unarmed_Attack_Punch_A",
    }
    base = ROOT / "Assets/Resources/AarisCharacters/Primary/Animations"
    assert set(kaykit["clips"]) == set(required)
    assert "sprint" not in kaykit["clips"]
    for clip, action in required.items():
        assert kaykit["clips"][clip]["source_action"] == action, (clip, action)

    provenance = json.loads((ROOT / "Assets/Resources/AarisCharacters/Primary/asset-source.json")
                            .read_text(encoding="utf-8"))
    sprint = provenance["sprint_animation"]
    assert sprint["source_action"] == "Sprint_Loop_Armature"
    assert sprint["license"] == "CC0-1.0"
    assert sprint["output_sha256"] == "ced84d553b95742e7e27b161985a08561a6a11397bacc2f187b373fdd4a6d99e"
    sprint_bytes = (base / "sprint.fbx").read_bytes()
    if sprint_bytes.startswith(b"version https://git-lfs.github.com/spec/v1"):
        pointer_lines = sprint_bytes.decode("ascii").splitlines()
        assert "oid sha256:" + sprint["output_sha256"] in pointer_lines
        assert "size 394796" in pointer_lines
    else:
        assert len(sprint_bytes) == 394796
        assert hashlib.sha256(sprint_bytes).hexdigest() == sprint["output_sha256"]

    for clip in tuple(source) + tuple(required) + ("sprint",):
        assert (base / (clip + ".fbx")).is_file(), f"Missing local {clip} FBX"
        assert (base / (clip + ".fbx.meta")).is_file(), f"Missing Unity GUID for {clip}"

    # The bundled RGBA atlas is the normal path. The original rasterizer
    # remains available for rebaking and a missing or invalid resource.
    header = (ROOT / "Assets/Resources/AarisHudAtlas.png").read_bytes()[:26]
    assert header.startswith(b"\x89PNG\r\n\x1a\n")
    assert struct.unpack(">IIBB", header[16:26]) == (384, 384, 8, 6)
    assert 'Resources.Load<Texture2D>("AarisHudAtlas")' in glyph
    assert glyph.count("new Texture2D(") == 1 and "BuildAtlas()" in glyph and "Sprite.Create" in glyph
    assert 'AddStickGraphic("Move Stick", AarisHudGlyphs.Ring' in hud
    layout = json.loads((ROOT / "Docs/MAP_LAYOUT.json").read_text())
    landmarks = json.loads((ROOT / "Assets/Resources/AarisTacticalLandmarks.json").read_text())
    assert landmarks["roads"] == [
        {"width": road["width"], "points": [{"x": round(p[0], 2), "y": round(p[2], 2)} for p in road["points"]]}
        for road in layout["roads"]
    ]
    assert landmarks["homes"] == [
        {"x": round(building["position_m"][0], 2), "y": round(building["position_m"][2], 2)}
        for building in layout["buildings"]
    ]
    assert "https://" not in glyph and "UnityWebRequest" not in hud
    assert "Resources.Load<Sprite>" not in hud
    print("PASS: five mobile controls, one motor, sprint/stance/combat, "
          "visual animation hooks, all script GUIDs and original offline icons")


if __name__ == "__main__":
    check()
