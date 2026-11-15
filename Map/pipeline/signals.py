"""Traffic lights (Plan TB3): where they are from the OSM signal nodes, everything else from generic rules.

OSM only says that a crossing or a junction has lights: `highway=traffic_signals` / `crossing=traffic_signals` on a
node. It has no poles, no phases and no timing, so:
  - signal nodes closer than SIGNAL_LINK m form one signalled junction; the traffic nodes within SIGNAL_NODE_R m of
    their centre are that junction (one real junction is several OSM nodes on dual carriageways);
  - an approach = the lanes of one road piece that enter the junction from outside. Lanes inside it get no light: a
    vehicle that passed the stop line finishes crossing;
  - stop line: STOP_BEFORE m before the OSM crossing when one lies on the lane, else the lane's end;
  - phases: approaches along the axis of the widest approach = phase 0, the others = phase 1 (timing lives in Unity);
  - pole: one per approach, on the sidewalk at the driver's right next to the stop line, head towards the drivers;
    searched backwards along the lane, then on the left, away from trees / bikes / props / the flyover.
Output for city.json "signals":
  junctions[]   id, x, y, nodes[] (OSM ids), signals (number of OSM signal nodes), links[] (junction links inside it)
  approaches[]  junction, phase, name, lanes[] (lane ids), stops[] (stop line, arc length on that lane), crossing (stop
                line comes from an OSM crossing), pole (false: no room found), x, y, yaw (head, deg, 0 = north, clockwise)
A signal node with no junction near it (crossing in the middle of a block) is flagged, not built.
"""
import math
import xml.etree.ElementTree as ET
from collections import defaultdict

import numpy as np
import shapely
from shapely.geometry import LineString, Point

from .osm import polygons_of

SIGNAL_LINK = 45.0        # m: signal nodes this close belong to one junction
SIGNAL_NODE_R = 30.0      # m: traffic nodes this close to the signals' centre are the junction
CROSSING_OFF = 1.5        # m: an OSM crossing is on a lane if within half the road + this of it
STOP_BEFORE = 3.0         # m: stop line before an OSM crossing
AXIS_DEG = 45.0           # deg: approaches within this of the main axis share its phase
POLE_BACK = 15.0          # m: how far behind the stop line a pole may stand
POLE_SIDE = 15.0          # m: how far from the rightmost lane
POLE_R = 0.35             # m: free sidewalk radius around the pole
CLEAR = dict(tree=1.0, moto=0.9, prop=0.8, pole=1.5)
FLY_CLEAR = 0.5           # m: the pole (5.8 m) does not fit under a flyover deck


def signal_nodes(osm_path, nodes, area):
    """OSM nodes tagged as lights, inside the map: [(id, (x, y))]."""
    out = []
    for n in ET.parse(osm_path).getroot().iter('node'):
        tags = {t.get('k'): t.get('v') for t in n.iter('tag')}
        if tags.get('highway') == 'traffic_signals' or tags.get('crossing') == 'traffic_signals':
            xy = nodes.get(n.get('id'))
            if xy is not None and area.contains(Point(xy)):
                out.append((n.get('id'), xy))
    return out


def _clusters(sig):
    parent = list(range(len(sig)))

    def find(i):
        while parent[i] != i:
            parent[i] = parent[parent[i]]
            i = parent[i]
        return i
    for i in range(len(sig)):
        for j in range(i):
            if math.dist(sig[i][1], sig[j][1]) < SIGNAL_LINK:
                parent[find(i)] = find(j)
    groups = defaultdict(list)
    for i, s in enumerate(sig):
        groups[find(i)].append(s)
    return list(groups.values())


def _axis_deg(h):
    return math.degrees(math.atan2(h[1], h[0])) % 180.0


def _end_heading(line, back=15.0):
    """Direction of the last `back` m of a lane (a small bend right at the end does not decide its phase)."""
    a = line.interpolate(max(line.length - back, 0.0))
    b = line.interpolate(line.length)
    v = np.array([b.x - a.x, b.y - a.y])
    n = np.linalg.norm(v)
    return v / n if n > 1e-9 else np.array([1.0, 0.0])


def _place_pole(line, stop, lane_w, walk, blocked, taken):
    """First free spot next to arc length `stop` of the rightmost lane: right side first, then left; (x, y) or None."""
    for sign in (1.0, -1.0):                       # right of the driver, then left (median, one-way streets)
        for back in np.arange(0.0, POLE_BACK + 0.1, 1.0):
            s = max(stop - back, 0.0)
            p = line.interpolate(s)
            q = line.interpolate(min(s + 0.5, line.length))
            dx, dy = q.x - p.x, q.y - p.y
            n = math.hypot(dx, dy)
            if n < 1e-6:
                continue
            rx, ry = dy / n * sign, -dx / n * sign
            for d in np.arange(lane_w / 2, POLE_SIDE, 0.25):
                c = Point(p.x + rx * d, p.y + ry * d)
                if blocked.contains(c) or not walk.contains(c.buffer(POLE_R, 8)):
                    continue
                if any(math.dist((c.x, c.y), o) < r for o, r in taken):
                    continue
                return c.x, c.y
    return None


def build_signals(osm_path, nodes, roads, traffic, walk_top, fly_foot, trees, motos, props, area, flags):
    sig = signal_nodes(osm_path, nodes, area)
    lanes = [l for l in traffic['_lanes'] if l['kind'] == 'lane']
    junction_nodes = {str(l['node']) for l in traffic['_lanes'] if l['kind'] == 'link'}
    road_of = {str(r['id']): r for r in roads}
    blocked = fly_foot.buffer(FLY_CLEAR) if not fly_foot.is_empty else Point(1e9, 1e9).buffer(1.0)
    shapely.prepare(blocked)
    obstacles = ([((t['x'], t['y']), CLEAR['tree']) for t in trees] + [((m['x'], m['y']), CLEAR['moto']) for m in motos]
                 + [((p['x'], p['y']), CLEAR['prop']) for p in props])
    junctions, approaches = [], []
    for members in _clusters(sig):
        cx = sum(s[1][0] for s in members) / len(members)
        cy = sum(s[1][1] for s in members) / len(members)
        inside = {n for n in junction_nodes if math.dist((cx, cy), nodes[n]) < SIGNAL_NODE_R}
        groups = defaultdict(list)
        for l in lanes:
            if str(l['n_to']) in inside and str(l['n_from']) not in inside and l['next'] \
                    and max(q[2] for q in l['pts']) < 0.05:
                groups[l['edge']].append(l)
        if len(groups) < 2:
            for s in members:
                flags.append(dict(kind='signal_no_junction', id=s[0], xy=s[1],
                                  msg=f"signal node {s[0]}: no junction with 2+ approaches within {SIGNAL_NODE_R:.0f} m, not built"))
            continue
        jid = len(junctions)
        junctions.append(dict(id=jid, x=round(cx, 2), y=round(cy, 2), nodes=sorted(inside), signals=len(members),
                              links=[l['id'] for l in traffic['_lanes'] if l['kind'] == 'link' and str(l['node']) in inside]))
        near = Point(cx, cy).buffer(SIGNAL_NODE_R + POLE_BACK + POLE_SIDE + 60.0)
        walk = walk_top.intersection(near)
        shapely.prepare(walk)
        taken = [o for o in obstacles if near.contains(Point(o[0]))]
        # the main axis: the widest approach
        order = sorted(groups.values(), key=lambda g: -sum(l['width'] for l in g))
        main = _axis_deg(_end_heading(LineString([q[:2] for q in order[0][0]['pts']])))
        for g in order:
            g.sort(key=lambda l: l['idx'])
            lines = [LineString([q[:2] for q in l['pts']]) for l in g]
            road = road_of.get(g[0]['road'])
            half = (road['width'] if road else 2 * g[0]['width']) / 2 + CROSSING_OFF
            stops, crossing = [], False
            for line in lines:
                ss = [line.project(Point(s[1])) for s in members if line.distance(Point(s[1])) < half]
                ss = [s for s in ss if 2.0 < s < line.length]
                crossing = crossing or bool(ss)
                stops.append(round(max(max(ss) - STOP_BEFORE, 1.0) if ss else line.length, 2))
            h = _end_heading(lines[0])
            diff = abs((_axis_deg(h) - main + 90.0) % 180.0 - 90.0)
            spot = _place_pole(lines[0], stops[0], g[0]['width'], walk, blocked, taken)
            if spot is None:
                spot = tuple(lines[0].interpolate(stops[0]).coords[0])
                flags.append(dict(kind='signal_no_pole', id=g[0]['id'], xy=spot,
                                  msg=f"lane {g[0]['id']} ({road['name'] if road else ''}): no free sidewalk for its pole"))
                has_pole = False
            else:
                taken.append((spot, CLEAR['pole']))
                has_pole = True
            approaches.append(dict(junction=jid, phase=0 if diff <= AXIS_DEG else 1, name=(road['name'] if road else '') or '',
                                   lanes=[l['id'] for l in g], stops=stops, crossing=crossing, pole=has_pole,
                                   x=round(spot[0], 2), y=round(spot[1], 2),
                                   yaw=round(math.degrees(math.atan2(-h[0], -h[1])) % 360.0, 1)))
    n_cross = sum(a['crossing'] for a in approaches)
    print(f"[signals] {len(sig)} signal nodes in the map -> {len(junctions)} junctions, {len(approaches)} approaches "
          f"({n_cross} stop lines from OSM crossings), {sum(a['pole'] for a in approaches)} poles")
    return dict(junctions=junctions, approaches=approaches)


def report_signals(path, signals, traffic, surface, sidewalk, nodes_xy=()):
    """Each junction: lanes, stop lines and poles coloured by phase, arrow = where the head looks."""
    import matplotlib
    matplotlib.use('Agg')
    import matplotlib.pyplot as plt
    lanes = traffic['_lanes']
    for j in signals['junctions']:
        x0, y0, x1, y1 = j['x'] - 75, j['y'] - 60, j['x'] + 75, j['y'] + 60
        fig, ax = plt.subplots(figsize=(14, 11.2), dpi=110)
        for geom, col in ((surface, '#d0d0d0'), (sidewalk, '#f0e0c0')):
            for p in polygons_of(geom):
                ax.fill(*p.exterior.xy, color=col, lw=0)
                for h in p.interiors:
                    ax.fill(*h.xy, color='white', lw=0)
        for l in lanes:
            xy = np.array([q[:2] for q in l['pts']])
            ax.plot(xy[:, 0], xy[:, 1], color='#808080' if max(q[2] for q in l['pts']) < 0.05 else '#c0c0ff',
                    lw=0.5 if l['kind'] == 'link' else 1.0)
        ax.scatter([x for x, _ in nodes_xy], [y for _, y in nodes_xy], marker='*', color='black', s=70, zorder=5)
        for a in signals['approaches']:
            if a['junction'] != j['id']:
                continue
            col = '#d02020' if a['phase'] == 0 else '#2060d0'
            for lid, s in zip(a['lanes'], a['stops']):
                line = LineString([q[:2] for q in lanes[lid]['pts']])
                p = line.interpolate(s)
                q = line.interpolate(max(s - 1.0, 0.0))
                dx, dy = p.x - q.x, p.y - q.y
                n = math.hypot(dx, dy) or 1.0
                w = lanes[lid]['width'] / 2
                ax.plot([p.x - dy / n * w, p.x + dy / n * w], [p.y + dx / n * w, p.y - dx / n * w], color=col, lw=3)
            if a['pole']:
                ax.plot(a['x'], a['y'], 'o', color=col, ms=7, zorder=6)
                ax.annotate('', xy=(a['x'] + 4 * math.sin(math.radians(a['yaw'])), a['y'] + 4 * math.cos(math.radians(a['yaw']))),
                            xytext=(a['x'], a['y']), arrowprops=dict(arrowstyle='-|>', color=col, lw=1.2), zorder=6)
            else:
                ax.plot(a['x'], a['y'], 'x', color='magenta', ms=10, zorder=6)
        ax.set_xlim(x0, x1); ax.set_ylim(y0, y1); ax.set_aspect('equal')
        ax.set_title(f"den giao thong, nut {j['id']}: do = pha 0, xanh = pha 1; vach = vach dung, cham + mui ten = cot va huong dau den; "
                     f"sao = diem OSM", fontsize=10)
        fig.tight_layout()
        fig.savefig(path.replace('.png', f"_{j['id']}.png"))
        plt.close(fig)
