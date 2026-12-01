"""Synthetic .osm files for the traffic behaviour experiments (no real map data needed).

    python Map/tools/make_test_osm.py [out_dir]        (default Map/test_osm/)

Writes:
  xroad.osm      one unsignalised crossroads, two 2-way tertiary roads, arms ~130 m
  xroad_sig.osm  the same crossroads with a traffic light (highway=traffic_signals on the centre node)
  road2.osm      a straight 2-way tertiary road, 320 m (oncoming-lane use, big vehicles)

Roads run to the edge of the bounds, so the traffic pipeline makes source / sink lanes at every arm end.
Build a Unity area from one of them with the window Hanoi/Tạo môi trường từ OSM, or in batch:
    Unity.exe -batchmode -projectPath Unity -executeMethod CityGenerator.RunBatch -osm Map/test_osm/xroad.osm -area xroad
"""
import math
import os
import sys

LAT0, LON0 = 21.0050, 105.8450           # somewhere in Hanoi; only used for the projection
KY = 110540.0
KX = 111320.0 * math.cos(math.radians(LAT0))


def ll(x, y):
    """metres (x east, y north, origin = centre) -> (lat, lon)"""
    return LAT0 + y / KY, LON0 + x / KX


def write(path, half_w, half_h, ways, signal_node=None):
    """ways: [(name, [(x, y), ...])]; nodes at the same (x, y) are shared, so roads meet at one node."""
    ids, nodes = {}, []
    def node(xy):
        key = (round(xy[0], 3), round(xy[1], 3))
        if key not in ids:
            ids[key] = 1000 + len(ids)
            nodes.append((ids[key], key))
        return ids[key]
    way_nodes = [(name, [node(p) for p in pts]) for name, pts in ways]
    lat0, lon0 = ll(-half_w, -half_h)
    lat1, lon1 = ll(half_w, half_h)
    out = ['<?xml version="1.0" encoding="UTF-8"?>',
           '<osm version="0.6" generator="make_test_osm.py">',
           f'  <bounds minlat="{lat0:.7f}" minlon="{lon0:.7f}" maxlat="{lat1:.7f}" maxlon="{lon1:.7f}"/>']
    for nid, (x, y) in nodes:
        lat, lon = ll(x, y)
        if signal_node is not None and (x, y) == signal_node:
            out.append(f'  <node id="{nid}" visible="true" version="1" lat="{lat:.7f}" lon="{lon:.7f}">')
            out.append('    <tag k="highway" v="traffic_signals"/>')
            out.append('  </node>')
        else:
            out.append(f'  <node id="{nid}" visible="true" version="1" lat="{lat:.7f}" lon="{lon:.7f}"/>')
    for i, (name, nids) in enumerate(way_nodes):
        out.append(f'  <way id="{100 + i}" visible="true" version="1">')
        out += [f'    <nd ref="{n}"/>' for n in nids]
        out.append('    <tag k="highway" v="tertiary"/>')
        out.append(f'    <tag k="name" v="{name}"/>')
        out.append('  </way>')
    out.append('</osm>')
    with open(path, 'w', encoding='utf-8') as f:
        f.write('\n'.join(out) + '\n')
    print(f'{path}: {len(nodes)} nodes, {len(ways)} ways')


def main(out_dir):
    os.makedirs(out_dir, exist_ok=True)
    h = 130.0                                # arm length; bounds = the arms' ends
    # each road split at the centre so that the centre is a shared node of 4 way ends
    cross = [('Đường A', [(-h, 0), (0, 0)]), ('Đường A', [(0, 0), (h, 0)]),
             ('Đường B', [(0, -h), (0, 0)]), ('Đường B', [(0, 0), (0, h)])]
    write(os.path.join(out_dir, 'xroad.osm'), h, h, cross)
    write(os.path.join(out_dir, 'xroad_sig.osm'), h, h, cross, signal_node=(0.0, 0.0))
    L = 160.0
    write(os.path.join(out_dir, 'road2.osm'), L, 60.0, [('Đường thẳng', [(-L, 0), (-L / 2, 0), (0, 0), (L / 2, 0), (L, 0)])])


if __name__ == '__main__':
    here = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    main(os.path.abspath(sys.argv[1]) if len(sys.argv) > 1 else os.path.join(here, 'test_osm'))
