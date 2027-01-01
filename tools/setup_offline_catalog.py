import json
import os
import shutil
import sys

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
AA_DIR = os.path.join(BASE_DIR, "karinrpgx_Data", "StreamingAssets", "aa")
SETTINGS_PATH = os.path.join(AA_DIR, "settings.json")
CATALOG_PATH = os.path.join(AA_DIR, "catalog.json")


def main():
    if not os.path.isfile(SETTINGS_PATH):
        print(f"ERROR: settings.json not found at {SETTINGS_PATH}")
        print("Place this script in your KarinOffline game folder (next to karinrpgx.exe).")
        sys.exit(1)

    if not os.path.isfile(CATALOG_PATH):
        print(f"WARNING: catalog.json not found yet at {CATALOG_PATH}")
        print("Copy your latest catalog_*.json to StreamingAssets/aa/catalog.json before launching offline.")

    backup_path = SETTINGS_PATH + ".bak"
    if not os.path.isfile(backup_path):
        shutil.copy2(SETTINGS_PATH, backup_path)
        print(f"Backed up original settings.json -> {os.path.basename(backup_path)}")

    with open(SETTINGS_PATH, "r", encoding="utf-8") as f:
        settings = json.load(f)

    settings["m_DisableCatalogUpdateOnStart"] = True
    settings["m_CatalogLocations"] = [
        {
            "m_Keys": ["AddressablesMainContentCatalog"],
            "m_InternalId": "{UnityEngine.AddressableAssets.Addressables.RuntimePath}/catalog.json",
            "m_Provider": "UnityEngine.ResourceManagement.ResourceProviders.ContentCatalogProvider",
            "m_Dependencies": [],
            "m_ResourceType": {
                "m_AssemblyName": "Unity.Addressables, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null",
                "m_ClassName": "UnityEngine.AddressableAssets.ResourceLocators.ContentCatalogData",
            },
            "SerializedData": [],
        }
    ]

    with open(SETTINGS_PATH, "w", encoding="utf-8") as f:
        json.dump(settings, f, separators=(",", ":"))

    print("Patched settings.json for portable offline catalog loading.")


if __name__ == "__main__":
    main()
