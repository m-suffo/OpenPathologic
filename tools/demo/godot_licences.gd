extends SceneTree
# Writes the licences of Godot and of what it carries, which the engine itself knows. Run by package_demo.py.

func _init() -> void:
	var file := FileAccess.open(OS.get_cmdline_user_args()[0], FileAccess.WRITE)
	file.store_string("Godot Engine %s\n\n%s\n" % [Engine.get_version_info().string, Engine.get_license_text()])
	for component in Engine.get_copyright_info():
		file.store_string("\n%s\n" % component.name)
		for part in component.parts:
			for owner in part.copyright:
				file.store_string("  (c) %s\n" % owner)
			file.store_string("  License: %s\n" % part.license)
	var texts := Engine.get_license_info()
	for name in texts:
		file.store_string("\n==== %s ====\n\n%s\n" % [name, texts[name]])
	file.close()
	quit()
