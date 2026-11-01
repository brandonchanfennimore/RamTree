from ramtree import role

helper = "/Applications/Helium.app/Contents/Frameworks/Helium Helper (Renderer).app/Contents/MacOS/Helium Helper (Renderer)"
assert role(helper + " --type=renderer --extension-process --lang=en") == "extension"
assert role(helper + " --type=renderer --lang=en") == "tab / window"
assert role("Helium Helper --type=gpu-process --gpu-recent-crash-count=0") == "graphics (GPU)"
assert role("Helium Helper --type=utility --utility-sub-type=network.mojom.NetworkService") == "network service"
assert role("Helium Helper --type=utility") == "utility"
assert role("/Applications/Helium.app/Contents/MacOS/Helium") == ""
print("ok")
