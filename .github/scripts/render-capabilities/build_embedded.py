"""Verify or rebuild P4 identities using official client metadata, JARs and mappings."""
import argparse
import hashlib
import json
from pathlib import Path
import struct
from zipfile import ZipFile

repo = Path(__file__).resolve().parents[3]
specs = repo / "src/RZeroF1.Minecraft.Projection/Capabilities"
output = specs / "p4-compatibility.json"
carriers = ("SpawnerRenderer", "CampfireRenderer", "SuspiciousSandRenderer", "BrushableBlockRenderer",
            "VaultRenderer", "TrialSpawnerRenderer", "ShelfRenderer")
nodes = set("empty model range_dispatch special composite bundle/selected_item select condition".split())
specials = set("banner bed bell book chest conduit copper_golem_statue decorated_pot end_cube hanging_sign head "
               "player_head shield shulker_box standing_sign trident".split())


def constant_strings(data):
    count = int.from_bytes(data[8:10], "big")
    offset, index = 10, 1
    texts, references = {}, []
    lengths = {3: 4, 4: 4, 5: 8, 6: 8, 7: 2, 8: 2, 9: 4, 10: 4, 11: 4, 12: 4,
               15: 3, 16: 2, 17: 4, 18: 4, 19: 2, 20: 2}
    while index < count:
        tag = data[offset]
        offset += 1
        if tag == 1:
            size = struct.unpack_from(">H", data, offset)[0]
            offset += 2
            texts[index] = data[offset:offset + size].decode("utf-8", "replace")
        else:
            size = lengths[tag]
            if tag == 8:
                references.append(struct.unpack_from(">H", data, offset)[0])
            if tag in (5, 6):
                index += 1
        offset += size
        index += 1
    return {texts[ref] for ref in references}


def identify(directory, census):
    version = directory.name
    path = directory / "client.jar"
    metadata = json.loads((directory / "client.json").read_bytes())
    raw = path.read_bytes()
    if metadata["id"] != version or hashlib.sha1(raw).hexdigest() != metadata["downloads"]["client"]["sha1"]:
        raise ValueError(f"{version}: client identity mismatch")
    digest = hashlib.sha256(raw).hexdigest()
    registered = next((row for row in census["versions"] if row["clientSha256"].lower() == digest), None)
    mapping = directory / "client-mappings.txt"
    targets = set(carriers) | {"ItemModels", "SpecialModelRenderers", "SpecialModelWrapper$Unbaked"}
    classes = {}
    if mapping.exists():
        mapping_bytes = mapping.read_bytes()
        if hashlib.sha1(mapping_bytes).hexdigest() != metadata["downloads"]["client_mappings"]["sha1"]:
            raise ValueError(f"{version}: mapping identity mismatch")
        for line in mapping_bytes.decode("utf-8").splitlines():
            if line.startswith(" ") or not line.endswith(":") or " -> " not in line:
                continue
            original, mapped = line[:-1].split(" -> ")
            name = original.rsplit(".", 1)[-1]
            if name in targets and original.startswith("net.minecraft.client.renderer."):
                classes[name] = mapped.replace(".", "/") + ".class"
    with ZipFile(path) as archive:
        entries = archive.NameToInfo
        for name in targets:
            if name not in classes:
                for folder in ("blockentity", "item", "special"):
                    member = f"net/minecraft/client/renderer/{folder}/{name}.class"
                    if member in entries:
                        classes[name] = member
        data_version = (json.loads(archive.read("version.json"))["world_version"] if "version.json" in entries
                        else {"1.8.9": None, "1.9.4": 184, "1.10.2": 512,
                              "1.11": 819, "1.11.2": 922, "1.12": 1139, "1.12.2": 1343,
                              "1.13": 1519, "1.13.2": 1631}[version])
        observed = {name for name in carriers if name in classes and classes[name] in entries}
        if registered:
            observed.update(row[2] for row in census["registrations"][registered["registrations"]] if row[2] in carriers)
        if not observed:
            raise ValueError(f"{version}: no carrier evidence")
        def registry(name, classified):
            if name not in classes:
                return []
            actual = constant_strings(archive.read(classes[name]))
            if actual - classified or not actual:
                raise ValueError(f"{version}: unclassified {name}: {actual - classified}")
            return sorted(actual)
        model_nodes = registry("ItemModels", nodes)
        special_codecs = registry("SpecialModelRenderers", specials)
        if bool(model_nodes) != ("assets/minecraft/items/diamond.json" in entries):
            raise ValueError(f"{version}: item definition/registry mismatch")
        def texture(name):
            return f"assets/minecraft/textures/entity/{name}.png" in entries
        def required_texture(*choices):
            found = [name for name in choices if texture(name)]
            if len(found) != 1:
                raise ValueError(f"{version}: unclassified entity texture layout {choices}: {found}")
            return found[0]
        pig = required_texture("pig/pig", "pig/temperate_pig", "pig/pig_temperate")
        for name in ("sheep/sheep", "slime/slime", "spider/spider", "spider/cave_spider"):
            required_texture(name)
        if "temperate" in pig:
            for variant in ("cold", "warm"):
                required_texture(pig.replace("temperate", variant))
        entities = dict(pig=pig, saddle=required_texture("pig/pig_saddle", "equipment/pig_saddle/saddle"),
                        wool=required_texture("sheep/sheep_fur", "sheep/sheep_wool"),
                        undercoat="sheep/sheep_wool_undercoat" if texture("sheep/sheep_wool_undercoat") else None,
                        spiderEyes=required_texture("spider_eyes", "spider/spider_eyes"))
        profile = dict(carriers=sorted(observed), nodes=model_nodes, specials=special_codecs, entities=entities,
                       legacyVariants="assets/minecraft/blockstates/mob_spawner.json" in entries and "normal" in
                       json.loads(archive.read("assets/minecraft/blockstates/mob_spawner.json")).get("variants", {}),
                       legacyChest=not texture("chest/normal_left"), splitItemAtlas="assets/minecraft/atlases/items.json" in entries,
                       shieldFolder=texture("shield/shield_base_nopattern"),
                       nodeTransform="SpecialModelWrapper$Unbaked" in classes and
                       "transformation" in constant_strings(archive.read(classes["SpecialModelWrapper$Unbaked"])),
                       specialTransformsInJson="transformation" in json.dumps(json.loads(archive.read("assets/minecraft/items/shield.json"))) if model_nodes else False)
    return [version, digest, data_version], profile


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("assets", type=Path)
    parser.add_argument("--versions", nargs="+")
    parser.add_argument("--write", action="store_true")
    args = parser.parse_args()
    census = json.loads((specs / "vanilla-capabilities.json").read_bytes())
    versions = args.versions or [row[0] for row in json.loads(output.read_bytes())["clients"]]
    clients, profiles = [], []
    for version in versions:
        row, profile = identify(args.assets / version, census)
        if profile not in profiles:
            profiles.append(profile)
        clients.append([*row, profiles.index(profile)])
    content = (json.dumps(dict(schema=1, profiles=profiles, clients=clients), indent=2) + "\n").encode()
    if args.write:
        output.write_bytes(content)
    elif content != output.read_bytes():
        raise SystemExit("P4 specification differs from verified official inputs")
    print(f"{len(clients)} exact clients, {len(profiles)} P4 mechanism profiles, SHA256 {hashlib.sha256(content).hexdigest()}")


if __name__ == "__main__":
    main()
