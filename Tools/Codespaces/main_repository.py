"""Validated identity of the Git repository and branch selected in Termux."""
from dataclasses import asdict, dataclass
import re


LOGIN_RE = re.compile(r"[A-Za-z0-9][A-Za-z0-9-]{0,38}\Z")
REPOSITORY_RE = re.compile(r"[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}\Z")
BRANCH_RE = re.compile(r"[A-Za-z0-9][A-Za-z0-9._/-]{0,249}\Z")


def validate_ref(repository, branch):
    if not isinstance(repository, str) or not REPOSITORY_RE.fullmatch(repository):
        raise ValueError("invalid repository")
    if repository.split("/")[1] in (".", ".."):
        raise ValueError("invalid repository")
    if (not isinstance(branch, str) or not BRANCH_RE.fullmatch(branch)
            or ".." in branch or branch.endswith(".")
            or any(not name or name.startswith(".") or name.endswith(".lock")
                   for name in branch.split("/"))):
        raise ValueError("invalid branch")


@dataclass(frozen=True)
class MainRepository:
    repository: str
    repository_id: int
    owner_id: int
    branch: str

    def __post_init__(self):
        validate_ref(self.repository, self.branch)
        for identity in (self.repository_id, self.owner_id):
            if type(identity) is not int or identity <= 0:
                raise ValueError("invalid GitHub identity")

    @property
    def owner(self):
        return self.repository.split("/")[0]

    @property
    def public_url(self):
        return f"https://github.com/{self.repository}.git"

    @property
    def remote(self):
        return f"aaris-master-{self.repository_id}"

    @property
    def ssh_url(self):
        return f"git@github-{self.remote}:{self.repository}.git"

    @property
    def key_name(self):
        return f"canonical-deploy-key-{self.repository_id}"

    def receipt(self):
        return asdict(self)


DEFAULT_MAIN = MainRepository("sundamunda299-rok/Unity-Game-Aris", 1476186335, 362433507, "main")
