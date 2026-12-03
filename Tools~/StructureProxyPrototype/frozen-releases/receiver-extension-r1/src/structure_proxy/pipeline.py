"""Staged offline API. Base/body generation is deliberately an external input."""
from dataclasses import dataclass
from collections.abc import Callable, Mapping
from .model import MeshData, StageResult, plain


@dataclass(frozen=True)
class ValidatedBase:
    """Producer-declared validated base; hashes identify evidence but do not prove it.

    This adapter does not independently accept contours. Callers must run the
    appropriate source, orientation, section and view checks before supplying it.
    """
    mesh: MeshData
    producer: str
    producer_report_sha256: str
    def __post_init__(self):
        if not self.producer.strip() or len(self.producer_report_sha256)!=64:
            raise ValueError('An explicit producer and its report SHA256 are required')
        int(self.producer_report_sha256,16)


def generate(base:ValidatedBase|None,stages=())->StageResult:
    """Compose explicit stages over a validated external base, without a model recipe.

    No automatic portal recognition, body contour discovery, target triangle
    budget, interior-intersection reconstruction or Unity integration is implied.
    Each stage is Callable[[MeshData], StageResult]; callers choose the order.
    """
    if base is None:raise NotImplementedError('Automatic base/body generation is not ported; supply a ValidatedBase')
    if not isinstance(base,ValidatedBase):raise TypeError('Expected a ValidatedBase with producer evidence')
    mesh=base.mesh;reports=[]
    for stage in stages:
        result=stage(mesh)
        if not isinstance(result,StageResult):raise TypeError('Stage must return StageResult')
        reports.append(plain(result.report));mesh=result.mesh
    return StageResult(mesh,dict(stage='generate-from-validated-base',producer=base.producer,
         producer_report_sha256=base.producer_report_sha256,input_content_sha256=base.mesh.digest(),
         output_content_sha256=mesh.digest(),stages=reports,
         unsupported=['Automatic portal discovery','Automatic base/body generation','Arbitrary interior intersections',
                      'Whole-model triangle budget guarantee','Unity integration','Bake/UV certification']))
