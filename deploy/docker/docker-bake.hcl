# Builds every Halcyon image (ADR 0028):
#
#   docker buildx bake -f deploy/docker/docker-bake.hcl            # tags them :dev, loads them locally
#   VERSION=1.2.3 REVISION=$(git rev-parse HEAD) REGISTRY=ghcr.io/me docker buildx bake -f deploy/docker/docker-bake.hcl
#
# Names are REGISTRY/halcyon-<name>. Tags are the version and sha-<commit>, never "latest"; "dev" locally.
# Context: the repository root. linux/amd64 only.

variable "REGISTRY" {
  default = "ghcr.io/halcyongrid"
}

# "dev" for a local build; a release passes the version (1.2.3, no leading v).
variable "VERSION" {
  default = "dev"
}

# The commit, for sha-<commit> and the revision label. Empty when not known.
variable "REVISION" {
  default = ""
}

group "default" {
  targets = ["halcyon-simulator", "halcyon-userserver", "halcyon-gridserver", "halcyon-messagingserver", "halcyon-aperture", "halcyon-inventoryserver", "halcyon-offlinemessages", "halcyon-gridpages", "halcyon-imbridge", "halcyon-tools"]
}

target "_common" {
  context    = "."
  dockerfile = "deploy/docker/Dockerfile"
  platforms  = ["linux/amd64"]
  args = {
    VERSION  = VERSION == "dev" ? "" : VERSION
    REVISION = REVISION
  }
}

target "halcyon-simulator" {
  inherits = ["_common"]
  target   = "halcyon-simulator"
  tags     = tags("halcyon-simulator")
}

target "halcyon-userserver" {
  inherits = ["_common"]
  target   = "halcyon-userserver"
  tags     = tags("halcyon-userserver")
}

target "halcyon-gridserver" {
  inherits = ["_common"]
  target   = "halcyon-gridserver"
  tags     = tags("halcyon-gridserver")
}

target "halcyon-messagingserver" {
  inherits = ["_common"]
  target   = "halcyon-messagingserver"
  tags     = tags("halcyon-messagingserver")
}

target "halcyon-aperture" {
  inherits = ["_common"]
  target   = "halcyon-aperture"
  tags     = tags("halcyon-aperture")
}

target "halcyon-inventoryserver" {
  inherits = ["_common"]
  target   = "halcyon-inventoryserver"
  tags     = tags("halcyon-inventoryserver")
}

target "halcyon-offlinemessages" {
  inherits = ["_common"]
  target   = "halcyon-offlinemessages"
  tags     = tags("halcyon-offlinemessages")
}

target "halcyon-gridpages" {
  inherits = ["_common"]
  target   = "halcyon-gridpages"
  tags     = tags("halcyon-gridpages")
}

target "halcyon-imbridge" {
  inherits = ["_common"]
  target   = "halcyon-imbridge"
  tags     = tags("halcyon-imbridge")
}

target "halcyon-tools" {
  inherits = ["_common"]
  target   = "halcyon-tools"
  tags     = tags("halcyon-tools")
}

function "tags" {
  params = [name]
  result = concat(
    ["${REGISTRY}/${name}:${VERSION}"],
    REVISION != "" ? ["${REGISTRY}/${name}:sha-${REVISION}"] : []
  )
}
