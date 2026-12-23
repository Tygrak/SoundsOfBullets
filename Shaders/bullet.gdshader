shader_type canvas_item;
render_mode unshaded;

// Port of Taisei's `sprite_bullet.frag.glsl`.
//
// Taisei bullet textures are *masks*, not coloured art: the RGB channels hold
// three separate coverage masks and the shader composes the final colour:
//
//   R = shadow / glow mask
//   G = body ("edge") mask
//   B = core mask
//
// Each bullet colour is therefore a material built from one texture plus four
// colours. Bullets sharing a (texture, colour) pair share a ShaderMaterial, and
// per-bullet position/rotation/alpha still come from the Sprite2D itself.

uniform vec4 edge_color : source_color = vec4(1.0, 1.0, 1.0, 1.0);
uniform vec4 core_color : source_color = vec4(1.0, 1.0, 1.0, 1.0);
uniform vec4 shifted_color0 : source_color = vec4(1.0, 1.0, 1.0, 1.0);
uniform vec4 shifted_color1 : source_color = vec4(1.0, 1.0, 1.0, 1.0);

uniform float shadow_threshold = 0.5;
uniform float shadow_strength = 0.35;
uniform float shadow_brightness = 0.25;
uniform float opacity = 1.0;
// Animated bullets use a horizontal frame atlas and per-instance frame in INSTANCE_CUSTOM.x.
uniform int frame_count = 1;

vec4 alpha_compose(vec4 bg, vec4 fg) {
	return fg + bg * (1.0 - fg.a);
}

void vertex() {
	if (frame_count > 1) {
		float frame = floor(INSTANCE_CUSTOM.x + 0.5);
		UV.x = (UV.x + frame) / float(frame_count);
	}
}

void fragment() {
	// Modulate colour coming from the MultiMesh instance color (alpha carries spawn fade-in).
	vec4 modulate = COLOR;

	vec4 mask = texture(TEXTURE, UV);

	if (mask.a <= 0.0) {
		discard;
	}

	vec4 ec = edge_color;
	ec = mix(ec, shifted_color0, mask.b);
	ec = mix(ec, shifted_color1, mask.r);

	float shadow_value = smoothstep(0.0, shadow_threshold, mask.r) * shadow_strength;
	vec4 shadow = vec4(ec.rgb * shadow_brightness, ec.a) * shadow_value;

	vec4 body = ec * mask.g + core_color * mask.b;

	COLOR = alpha_compose(shadow, body) * opacity;
	COLOR.a *= mask.a * modulate.a;
}
