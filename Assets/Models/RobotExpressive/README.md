# RobotExpressive

Model and 14 skeletal animations used to showcase Orion Engine's glTF 2.0 skeletal import + GPU skinning.

- Source: https://threejs.org/examples/models/gltf/RobotExpressive/RobotExpressive.glb (three.js examples)
- Model by Tomás Laulhé (https://www.patreon.com/quaternius) — CC0 1.0
- Modifications by Don McCurdy: facial expression morph targets, FBX2glTF conversion, reduced material metalness

The importer merges all mesh parts into one skinned mesh (3 material sub-meshes), builds a 74-bone / 57-slot skinning
palette and extracts every animation as a skeletal `.anim` clip in `Assets/Models/RobotExpressive/Animations/`.
