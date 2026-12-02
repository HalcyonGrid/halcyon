This folder is empty on purpose. The regions of the Compose test grid mount a folder at `/config/seed`, and this is what they mount when the grid is
started without the seed world (a plain `docker compose up`, or `HALCYON_SEED=0 mise run grid:up`): nothing to load. With the seed on, `mise run grid:up`
mounts `artifacts/seed` instead, where `mise run seed:build` writes `region-a.oar`, `region-b.oar` and the map lab's `lab-NN.oar`. See the README one level up, "The test world".
