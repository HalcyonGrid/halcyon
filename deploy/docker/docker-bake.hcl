# Builds every Halcyon image (ADR 0028):
#
#   docker buildx bake -f deploy/docker/docker-bake.hcl            # tags them :dev, loads them locally
#   VERSION=10.0.0 REVISION=$(git rev-parse HEAD) REGISTRY=ghcr.io/me PLATFORMS=linux/amd64,linux/arm64 docker buildx bake -f deploy/docker/docker-bake.hcl --push
#   docker buildx bake -f deploy/docker/docker-bake.hcl --set '*.platform=linux/arm64'   # arm64 on an amd64 machine, loaded locally
#
# Names are REGISTRY/halcyon-<name>. Tags are the version and sha-<commit>, never "latest"; "dev" locally.
# Context: the repository root. The images are built for linux/amd64 and linux/arm64 (the release workflow sets
# PLATFORMS to both and pushes the manifest list). A local build has no PLATFORMS and builds the machine's own
# platform, because docker cannot --load a multi-platform image; the Dockerfile cross-publishes, so the other platform
# needs no emulation to build (running it does; docs/containers.md).
#
# The default group is the release: the images a grid runs. halcyon-imbridge (the phone bridge, experimental and shelved)
# is NOT in it, so the release workflow does not build or push it. It stays a target: build it from source by name,
#
#   docker buildx bake -f deploy/docker/docker-bake.hcl halcyon-imbridge      # or: mise run images:build:imbridge
#
# The group "all" is the release images and the bridge together (what `mise run test:containers` builds, because the
# container tests run the bridge overlay).

variable "REGISTRY" {
  default = "ghcr.io/halcyongrid"
}

# The platforms to build, comma-separated: "linux/amd64,linux/arm64" for a release. Empty builds the builder's own
# platform, which is what a local build (--load) can hold.
variable "PLATFORMS" {
  default = ""
}

# "dev" for a local build; a release passes the version (10.0.0 or 10.0.0-rc.1, no leading v).
variable "VERSION" {
  default = "dev"
}

# The commit, for sha-<commit> and the revision label. Empty when not known.
variable "REVISION" {
  default = ""
}

# What a release builds and pushes. Never the bridge (see the header).
group "default" {
  targets = ["halcyon-simulator", "halcyon-userserver", "halcyon-gridserver", "halcyon-messagingserver", "halcyon-aperture", "halcyon-inventoryserver", "halcyon-offlinemessages", "halcyon-gridpages", "halcyon-tools"]
}

# The release images and the experimental bridge, for the container tests (a test keeps this list equal to "default" plus the bridge).
group "all" {
  targets = ["halcyon-simulator", "halcyon-userserver", "halcyon-gridserver", "halcyon-messagingserver", "halcyon-aperture", "halcyon-inventoryserver", "halcyon-offlinemessages", "halcyon-gridpages", "halcyon-imbridge", "halcyon-tools"]
}

target "_common" {
  context    = "."
  dockerfile = "deploy/docker/Dockerfile"
  platforms  = PLATFORMS == "" ? [] : split(",", PLATFORMS)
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

# Experimental (the phone bridge is shelved): not in the default group, built by name. docs/in-world-messaging.md.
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
