/**************************************************************************/
/*  gd_mono.h                                                             */
/**************************************************************************/
/*                         This file is part of:                          */
/*                             GODOT ENGINE                               */
/*                        https://godotengine.org                         */
/**************************************************************************/
/* Copyright (c) 2014-present Godot Engine contributors (see AUTHORS.md). */
/* Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.                  */
/*                                                                        */
/* Permission is hereby granted, free of charge, to any person obtaining  */
/* a copy of this software and associated documentation files (the        */
/* "Software"), to deal in the Software without restriction, including    */
/* without limitation the rights to use, copy, modify, merge, publish,    */
/* distribute, sublicense, and/or sell copies of the Software, and to     */
/* permit persons to whom the Software is furnished to do so, subject to  */
/* the following conditions:                                              */
/*                                                                        */
/* The above copyright notice and this permission notice shall be         */
/* included in all copies or substantial portions of the Software.        */
/*                                                                        */
/* THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,        */
/* EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF     */
/* MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. */
/* IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY   */
/* CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,   */
/* TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE      */
/* SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.                 */
/**************************************************************************/

#pragma once

#include "core/object/object.h"
#include "core/string/ustring.h"

#include <cstdint>

#ifndef GD_CLR_STDCALL
#ifdef WIN32
#define GD_CLR_STDCALL __stdcall
#else
#define GD_CLR_STDCALL
#endif
#endif

namespace gdmono {

#ifdef TOOLS_ENABLED
struct PluginCallbacks {
	// Loads the assemblies of the C# projects (main project and sub-projects) that are not loaded yet.
	// Arguments: main project assembly path, Godot project directory, out: loaded main project assembly path.
	using FuncLoadProjectAssemblyCallback = bool(GD_CLR_STDCALL *)(const char16_t *, const char16_t *, String *);
	using FuncLoadToolsAssemblyCallback = Object *(GD_CLR_STDCALL *)(const char16_t *, const void **, int32_t);
	// Unloads the project assemblies pending reload (see PrepareProjectReloadCallback), or all of them.
	using FuncUnloadProjectPluginCallback = bool(GD_CLR_STDCALL *)();
	using FuncIsProjectReloadNeededCallback = bool(GD_CLR_STDCALL *)();
	// Determines which project assemblies must be reloaded. Arguments: full reload, out: is partial reload.
	using FuncPrepareProjectReloadCallback = bool(GD_CLR_STDCALL *)(bool, bool *);
	using FuncSkipPendingProjectChangesCallback = void(GD_CLR_STDCALL *)();
	FuncLoadProjectAssemblyCallback LoadProjectAssemblyCallback = nullptr;
	FuncLoadToolsAssemblyCallback LoadToolsAssemblyCallback = nullptr;
	FuncUnloadProjectPluginCallback UnloadProjectPluginCallback = nullptr;
	FuncIsProjectReloadNeededCallback IsProjectReloadNeededCallback = nullptr;
	FuncPrepareProjectReloadCallback PrepareProjectReloadCallback = nullptr;
	FuncSkipPendingProjectChangesCallback SkipPendingProjectChangesCallback = nullptr;
};
#endif

} // namespace gdmono

class GDMono {
	bool initialized = false;
	bool runtime_initialized = false;
	bool finalizing_scripts_domain = false;

	void *hostfxr_dll_handle = nullptr;
	void *coreclr_dll_handle = nullptr;

	String project_assembly_path;
	uint64_t project_assembly_modified_time = 0;
#ifdef GD_MONO_HOT_RELOAD
	int project_load_failure_count = 0;
#endif

#ifdef TOOLS_ENABLED
	bool _load_project_assembly();
	void _try_load_project_assembly();
#endif

#ifdef DEBUG_ENABLED
	uint64_t api_core_hash = 0;
#endif // DEBUG_ENABLED
#ifdef TOOLS_ENABLED
	uint64_t api_editor_hash = 0;
#endif
	void _init_godot_api_hashes();

#ifdef TOOLS_ENABLED
	gdmono::PluginCallbacks plugin_callbacks;
#endif

protected:
	static GDMono *singleton;

public:
#ifdef DEBUG_ENABLED
	uint64_t get_api_core_hash();
#ifdef TOOLS_ENABLED
	uint64_t get_api_editor_hash();
#endif // TOOLS_ENABLED
#endif // DEBUG_ENABLED

	_FORCE_INLINE_ static String get_expected_api_build_config() {
#ifdef TOOLS_ENABLED
		return "Debug";
#else
#ifdef DEBUG_ENABLED
		return "Debug";
#else
		return "Release";
#endif // DEBUG_ENABLED
#endif
	}

	static GDMono *get_singleton() {
		return singleton;
	}

	_FORCE_INLINE_ bool is_initialized() const {
		return initialized;
	}
	_FORCE_INLINE_ bool is_runtime_initialized() const {
		return runtime_initialized;
	}
	_FORCE_INLINE_ bool is_finalizing_scripts_domain() {
		return finalizing_scripts_domain;
	}

	_FORCE_INLINE_ const String &get_project_assembly_path() const {
		return project_assembly_path;
	}
	_FORCE_INLINE_ uint64_t get_project_assembly_modified_time() const {
		return project_assembly_modified_time;
	}

#ifdef TOOLS_ENABLED
	const gdmono::PluginCallbacks &get_plugin_callbacks() {
		return plugin_callbacks;
	}
#endif

#ifdef GD_MONO_HOT_RELOAD
	void reload_failure();
	// When reloading only some of the project assemblies (partial reload), unloading failures are not counted
	// nor reported, as the caller is expected to retry with a full reload.
	Error reload_project_assemblies(bool p_is_partial = false);
	bool is_project_reload_needed();
	bool prepare_project_reload(bool p_full_reload, bool &r_is_partial);
#endif

	bool should_initialize();

	void initialize();

	GDMono();
	~GDMono();
};

namespace MonoBind {

class GodotSharp : public Object {
	GDCLASS(GodotSharp, Object);

protected:
	static GodotSharp *singleton;

public:
	static GodotSharp *get_singleton() { return singleton; }

	void reload_assemblies();

	GodotSharp();
	~GodotSharp();
};

} // namespace MonoBind
