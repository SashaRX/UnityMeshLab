import unittest
import numpy as np
from structure_proxy import MeshData
from structure_proxy.analysis_adjacency import analyze_chart_boundaries


def adjacent():
    v=np.array([[0,0,0],[1,0,0],[1,1,0],[1,0,0],[2,0,0],[1,1,0]],float)
    f=np.array([[0,1,2],[3,4,5]])
    return v,f

class AnalysisAdjacencyTests(unittest.TestCase):
    def test_reciprocal_positive_length_boundary_match_is_analysis_only(self):
        v,f=adjacent();m=MeshData(v,f);before=m.digest();r=analyze_chart_boundaries(m)
        self.assertEqual(len(r.links),1);self.assertEqual(before,m.digest())
        np.testing.assert_array_equal(m.faces,f);self.assertFalse(r.report['topology_weld_performed'])
        self.assertEqual(r.source_content_sha256,m.digest())
    def test_coincident_double_sheets_do_not_gain_links(self):
        v,f=adjacent();v=np.vstack([v,v]);f=np.vstack([f,f+6]);r=analyze_chart_boundaries(MeshData(v,f))
        self.assertEqual(len(r.links),0)
    def test_three_way_multiplicity_is_ambiguous(self):
        v,f=adjacent();v=np.vstack([v,v[3:]]);f=np.vstack([f,[6,7,8]])
        self.assertEqual(len(analyze_chart_boundaries(MeshData(v,f)).links),0)
    def test_point_only_contact_is_not_adjacency(self):
        v,f=adjacent();v[3:]+=[0,1,0]
        self.assertEqual(len(analyze_chart_boundaries(MeshData(v,f)).links),0)
    def test_opposite_or_noncoplanar_faces_rejected(self):
        v,f=adjacent();f[1]=f[1,::-1]
        self.assertEqual(len(analyze_chart_boundaries(MeshData(v,f)).links),0)
        v,f=adjacent();v[4,2]=1
        self.assertEqual(len(analyze_chart_boundaries(MeshData(v,f)).links),0)
    def test_uv_and_material_mismatch_rejected(self):
        v,f=adjacent();uv=v[f][...,:2].copy();uv[1]+=1
        self.assertEqual(len(analyze_chart_boundaries(MeshData(v,f,corner_attributes={'uv':uv})).links),0)
        self.assertEqual(len(analyze_chart_boundaries(MeshData(v,f,materials=np.array([0,1]))).links),0)
    def test_missing_channels_are_not_certified(self):
        v,f=adjacent();r=analyze_chart_boundaries(MeshData(v,f))
        self.assertEqual(r.report['validated_attribute_channels'],())
        self.assertFalse(r.report['material_channel_present'])
        self.assertIn('not validated',r.report['absent_channels_notice'])
    def test_graph_rejects_changed_source(self):
        v,f=adjacent();r=analyze_chart_boundaries(MeshData(v,f))
        with self.assertRaisesRegex(ValueError,'identity'):r.components(MeshData(v+1,f),[0,1])
    def test_eligible_subset_cannot_bridge_through_omitted_faces(self):
        v,f=adjacent();m=MeshData(v,f);r=analyze_chart_boundaries(m)
        self.assertEqual(r.components(m,[0,1]),[[0,1]]);self.assertEqual(r.components(m,[1]),[[1]])
