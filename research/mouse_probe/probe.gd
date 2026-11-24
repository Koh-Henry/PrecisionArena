extends Node2D
# Sums InputEventMouseMotion.screen_relative per mouse mode.
# Space: toggle captured/visible. R: reset totals. Escape: quit.

@onready var _label: Label = $Label

var _captured_total := Vector2.ZERO
var _captured_count := 0
var _visible_total := Vector2.ZERO
var _visible_count := 0


func _ready() -> void:
	Input.mouse_mode = Input.MOUSE_MODE_VISIBLE
	_update_label()


func _input(event: InputEvent) -> void:
	if event is InputEventMouseMotion:
		if Input.mouse_mode == Input.MOUSE_MODE_CAPTURED:
			_captured_total += event.screen_relative
			_captured_count += 1
		else:
			_visible_total += event.screen_relative
			_visible_count += 1
		_update_label()
	elif event is InputEventKey and event.pressed and not event.echo:
		match event.keycode:
			KEY_SPACE:
				if Input.mouse_mode == Input.MOUSE_MODE_CAPTURED:
					Input.mouse_mode = Input.MOUSE_MODE_VISIBLE
				else:
					Input.mouse_mode = Input.MOUSE_MODE_CAPTURED
			KEY_R:
				_captured_total = Vector2.ZERO
				_captured_count = 0
				_visible_total = Vector2.ZERO
				_visible_count = 0
			KEY_ESCAPE:
				get_tree().quit()
		_update_label()


func _update_label() -> void:
	var mode := "CAPTURED" if Input.mouse_mode == Input.MOUSE_MODE_CAPTURED else "VISIBLE"
	_label.text = "Mode: %s  (Space toggles, R resets, Esc quits)\nCaptured: X=%.1f Y=%.1f events=%d\nVisible:  X=%.1f Y=%.1f events=%d" % [
		mode,
		_captured_total.x, _captured_total.y, _captured_count,
		_visible_total.x, _visible_total.y, _visible_count,
	]
