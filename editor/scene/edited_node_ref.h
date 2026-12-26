/**************************************************************************/
/*  edited_node_ref.h                                                     */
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
#include "core/variant/variant.h"

// Remembers the node an editor plugin is currently editing.
// Plugins are only told to stop editing after the fact, so a node deleted by a script (e.g. `queue_free()` in a
// tool script) while it was selected used to leave them with a dangling pointer, which crashed the editor.
// This looks the node up by its ID instead, so it reads as `nullptr` once the node is deleted.
template <typename T>
class EditedNodeRef {
	ObjectID id;

public:
	_FORCE_INLINE_ T *get() const { return id.is_valid() ? ObjectDB::get_instance<T>(id) : nullptr; }
	_FORCE_INLINE_ operator T *() const { return get(); }
	_FORCE_INLINE_ T *operator->() const { return get(); }
	operator Variant() const { return Variant(get()); } // For undo/redo arguments.

	EditedNodeRef &operator=(T *p_node) {
		id = p_node ? p_node->get_instance_id() : ObjectID();
		return *this;
	}
};
