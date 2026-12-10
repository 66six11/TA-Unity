# Connectivity and far-side outline adapted from SloanePixelartURP.
# Copyright (c) 2024 Sloane. MIT license, see LICENSE.Sloane.txt.
bl_info = {
    "name": "TA Pixel Render",
    "version": (1, 2, 0),
    "blender": (5, 4, 0),
    "location": "Properties > Output > TA Pixel Render",
    "category": "Render",
}

from pathlib import Path
from tempfile import TemporaryDirectory

import bpy
import numpy as np
from bpy.props import BoolProperty, FloatProperty, FloatVectorProperty, IntProperty
from bpy.props import PointerProperty, StringProperty


def frame_size(render, target_height):
    width = max(1, render.resolution_x * render.resolution_percentage // 100)
    height = max(1, render.resolution_y * render.resolution_percentage // 100)
    zoom = max(1, int(height / target_height + 0.5))
    grid_width = (width + zoom - 1) // zoom
    grid_height = (height + zoom - 1) // zoom
    return width, height, zoom, grid_width, grid_height


def sample_centers(image, scale):
    center = scale // 2
    return image[center::scale, center::scale]


def apply_outline(color, position, normal, forward, scale, threshold, tint, solid):
    length = np.linalg.norm(normal, axis=-1)
    covered = (length > 1e-5) & np.isfinite(length) & np.isfinite(position).all(axis=-1)
    position = np.where(covered[..., None], position, 0)
    normal = np.divide(normal, length[..., None], out=np.zeros_like(normal),
                       where=covered[..., None])
    normal_z = np.maximum(np.abs(normal @ forward), 0.05)

    # Store the break at the lower-index endpoint of each horizontal/vertical pair.
    pixel = sample_centers(color, scale)
    depth = sample_centers(position, scale) @ forward
    coverage = sample_centers(covered, scale)
    opacity = pixel[..., 3:4]
    surface_color = np.divide(pixel[..., :3], opacity, out=np.zeros_like(pixel[..., :3]),
                              where=opacity > 1e-5)
    ink = np.zeros_like(surface_color)
    count = np.zeros(pixel.shape[:2], dtype=np.uint8)

    for axis in (0, 1):
        # Move the comparison axis first so both directions use the same pair data.
        points = np.moveaxis(position, axis, 0)
        normals = np.moveaxis(normal, axis, 0)
        denominators = np.moveaxis(normal_z, axis, 0)
        valid = np.moveaxis(covered, axis, 0)
        delta = points[1:] - points[:-1]
        error_a = np.abs(np.einsum("...i,...i->...", normals[:-1], delta)) / denominators[:-1]
        error_b = np.abs(np.einsum("...i,...i->...", normals[1:], delta)) / denominators[1:]
        broken = (valid[:-1] != valid[1:]) | (
            valid[:-1] & valid[1:] & (error_a > threshold) & (error_b > threshold)
        )
        # Each output-pixel pair spans exactly `scale` adjacent information texels.
        start = scale // 2
        pair_count = pixel.shape[axis] - 1
        crossed = broken[start:start + pair_count * scale, start::scale]
        disconnected = crossed.reshape(pair_count, scale, crossed.shape[1]).any(axis=1)

        z = np.moveaxis(depth, axis, 0)
        hits = np.moveaxis(coverage, axis, 0)
        colors = np.moveaxis(surface_color, axis, 0)
        sums = np.moveaxis(ink, axis, 0)
        weights = np.moveaxis(count, axis, 0)
        for near, far in ((slice(1, None), slice(None, -1)), (slice(None, -1), slice(1, None))):
            draw = disconnected & hits[near] & (~hits[far] | (z[near] < z[far]))
            line = tint if solid else colors[near] * tint
            sums[far] += np.where(draw[..., None], line, 0)
            weights[far] += draw

    outlined = pixel.copy()
    draw = count > 0
    outlined[draw, :3] = ink[draw] / count[draw, None]
    outlined[draw, 3] = 1
    return outlined


LUMINANCE_WEIGHTS = (0.2126, 0.7152, 0.0722)
PREVIEW_PASSES = ("use_pass_z", "use_pass_position", "use_pass_normal")
PREVIEW_TAG = "ta_pixel_render_preview"
PREVIEW_SAMPLING_SNAPSHOT = "ta_pixel_render_previous_viewport_sampling"


def quantize_luminance(pixel, steps):
    # Scene-linear RGB with Blender's default Rec.709 working primaries.
    rgb = pixel[..., :3]
    alpha = pixel[..., 3]
    luma = rgb @ np.array(LUMINANCE_WEIGHTS, dtype=np.float32)
    mask = (luma > 0) & (alpha > 0) & np.isfinite(luma)
    exposure = np.log2(luma[mask] / alpha[mask])
    band = np.floor(exposure * steps + 0.5) / steps
    rgb[mask] *= np.exp2(band - exposure)[:, None]


def preview_effect(scene):
    return next((effect for effect in scene.compositor_effects
                 if effect.node_group and effect.node_group.get(PREVIEW_TAG)), None)


def build_preview_graph(tree, layer):
    def node(kind, inputs=(), **properties):
        result = tree.nodes.new(kind)
        for name, value in properties.items():
            setattr(result, name, value)
        column = 0
        for key, value in inputs:
            if isinstance(value, bpy.types.NodeSocket):
                tree.links.new(value, result.inputs[key])
                column = max(column, round(value.node.location.x / 190) + 1)
            else:
                result.inputs[key].default_value = value
        row = columns.get(column, 0)
        result.location = (column * 190, -row * 205)
        columns[column] = row + 1
        return result

    def math(operation, *values):
        return node("ShaderNodeMath", enumerate(values), operation=operation).outputs["Value"]

    def vector(operation, *values, scale=None):
        inputs = list(enumerate(values))
        if scale is not None:
            inputs.append(("Scale", scale))
        result = node("ShaderNodeVectorMath", inputs, operation=operation)
        return result.outputs["Value" if operation in {"LENGTH", "DOT_PRODUCT"} else "Vector"]

    def parameter(name):
        return node("ShaderNodeValue", name=name, label=name).outputs[0]

    def sample(image, uv):
        return node("CompositorNodeMapUV", (
            ("Image", image), ("UV", uv), ("Interpolation", "Nearest"),
            ("Extension X", "Extend"), ("Extension Y", "Extend"),
        )).outputs[0]

    def alpha(image):
        return node("CompositorNodeSeparateColor", ((0, image),)).outputs["Alpha"]

    columns = {}
    for direction in ("INPUT", "OUTPUT"):
        tree.interface.new_socket(name="Image", in_out=direction, socket_type="NodeSocketColor")
    original = node("NodeGroupInput").outputs["Image"]
    source = node("CompositorNodeRLayers", scene=layer.id_data, layer=layer.name,
                  name="Viewport Passes")
    coord = node("CompositorNodeImageCoordinates", ((0, original),)).outputs["Normalized"]
    info = node("CompositorNodeImageInfo", ((0, original),)).outputs["Resolution"]
    uv_axes = node("ShaderNodeSeparateXYZ", ((0, coord),)).outputs
    dimensions = node("ShaderNodeSeparateXYZ", ((0, info),)).outputs
    block = math("MAXIMUM", math("ROUND", math("DIVIDE", dimensions["Y"],
                                             parameter("Target Pixel Height"))), 1.0)
    center = math("ADD", math("FLOOR", math("MULTIPLY", block, 0.5)), 0.5)
    grid = [math("CEIL", math("DIVIDE", dimensions[axis], block)) for axis in ("X", "Y")]
    size = node("ShaderNodeCombineXYZ", enumerate(grid)).outputs[0]
    blank = node("CompositorNodeBlankImage", (("Size", size),)).outputs[0]
    logical_uv = node("CompositorNodeImageCoordinates", ((0, blank),)).outputs["Normalized"]
    logical_axes = node("ShaderNodeSeparateXYZ", ((0, logical_uv),)).outputs
    centers = []
    presentation = []
    for index, axis in enumerate(("X", "Y")):
        extent = dimensions[axis]
        cells = grid[index]
        excess = math("SUBTRACT", math("MULTIPLY", cells, block), extent)
        crop = math("FLOOR", math("MULTIPLY", excess, 0.5))
        source_cell = math("FLOOR", math("MULTIPLY", logical_axes[axis], cells))
        texel = math("ADD", math("MULTIPLY", source_cell, block), math("SUBTRACT", center, crop))
        centers.append(math("DIVIDE", texel, extent))
        pixel = math("ADD", math("MULTIPLY", uv_axes[axis], extent), crop)
        destination = math("FLOOR", math("DIVIDE", pixel, block))
        presentation.append(math("DIVIDE", math("ADD", destination, 0.5), cells))
    uv = node("ShaderNodeCombineXYZ", ((0, centers[0]), (1, centers[1]), (2, 1.0))).outputs[0]
    color = sample(original, uv)
    color.node.name = "Pixel Color"

    position = sample(source.outputs["Position"], uv)
    normal_raw = sample(source.outputs["Normal"], uv)
    normal = vector("NORMALIZE", normal_raw)
    covered = math("GREATER_THAN", vector("LENGTH", normal_raw), 1e-5)
    depth = sample(source.outputs["Depth"], uv)
    threshold = parameter("Connectivity Threshold")
    tint = node("CompositorNodeCombineColor", name="Outline Tint").outputs[0]
    solid = parameter("Solid Outline")
    ink = (0.0, 0.0, 0.0)
    count = 0.0
    for axis, sign in ((0, -1.0), (0, 1.0), (1, -1.0), (1, 1.0)):
        neighbor_uv = centers.copy()
        step = math("DIVIDE", block, dimensions[axis])
        neighbor_uv[axis] = math("ADD" if sign > 0 else "SUBTRACT", centers[axis], step)
        neighbor = node("ShaderNodeCombineXYZ", (*enumerate(neighbor_uv), (2, 1.0))).outputs[0]
        near_position = sample(source.outputs["Position"], neighbor)
        near_normal_raw = sample(source.outputs["Normal"], neighbor)
        near_normal = vector("NORMALIZE", near_normal_raw)
        near_depth = sample(source.outputs["Depth"], neighbor)
        near_covered = math("GREATER_THAN", vector("LENGTH", near_normal_raw), 1e-5)
        delta = vector("SUBTRACT", near_position, position)
        error = math("ABSOLUTE", vector("DOT_PRODUCT", normal, delta))
        near_error = math("ABSOLUTE", vector("DOT_PRODUCT", near_normal, delta))
        broken = math("GREATER_THAN", math("MINIMUM", error, near_error), threshold)
        closer = math("LESS_THAN", near_depth, depth)
        on_background = math("SUBTRACT", 1.0, covered)
        weight = math("MULTIPLY", near_covered,
                      math("MAXIMUM", on_background, math("MULTIPLY", broken, closer)))
        neighbor_color = sample(original, neighbor)
        opacity = math("MAXIMUM", alpha(neighbor_color), 1e-5)
        straight = vector("SCALE", neighbor_color, scale=math("DIVIDE", 1.0, opacity))
        tone = node("ShaderNodeMix", ((0, solid), (4, straight), (5, (1.0, 1.0, 1.0))),
                    data_type="VECTOR").outputs[1]
        ink = vector("ADD", ink, vector("SCALE", vector("MULTIPLY", tone, tint), scale=weight))
        count = math("ADD", count, weight)

    outline_color = vector("SCALE", ink, scale=math("DIVIDE", 1.0, math("MAXIMUM", count, 1.0)))
    node("ShaderNodeMix", (
        (0, math("GREATER_THAN", count, 0.0)), (6, color), (7, outline_color),
    ), data_type="RGBA", name="Outlined Color")

    # Keep alpha in the quantization input so transparent samples use straight luminance.
    quantize = node("NodeReroute", ((0, color),), name="Quantization Input")
    image = quantize.outputs[0]
    steps = parameter("Luminance Steps")
    opacity = alpha(image)
    luma = math("DIVIDE", vector("DOT_PRODUCT", image, LUMINANCE_WEIGHTS),
                math("MAXIMUM", opacity, 1e-5))
    exposure = math("LOGARITHM", math("MAXIMUM", luma, 1e-12), 2.0)
    band = math("DIVIDE", math("FLOOR", math("ADD", math("MULTIPLY", exposure, steps), 0.5)), steps)
    gain = math("POWER", 2.0, math("SUBTRACT", band, exposure))
    valid_luma = math("MULTIPLY", math("GREATER_THAN", luma, 0.0),
                      math("GREATER_THAN", opacity, 0.0))
    gain = math("ADD", 1.0, math("MULTIPLY", math("SUBTRACT", gain, 1.0), valid_luma))
    rgb = vector("SCALE", image, scale=gain)
    node("CompositorNodeSetAlpha", (
        ("Image", rgb), ("Alpha", opacity), ("Type", "Replace Alpha"),
    ), name="Quantized Color")
    grid_input = node("NodeReroute", ((0, color),), name="Presentation Input")
    presentation_uv = node("ShaderNodeCombineXYZ", (*enumerate(presentation), (2, 1.0))).outputs[0]
    image = sample(grid_input.outputs[0], presentation_uv)
    node("NodeGroupOutput", (("Image", image),), name="Preview Output")


def update_preview(settings, _context):
    effect = preview_effect(settings.id_data)
    if effect is None:
        return
    tree = effect.node_group
    nodes = tree.nodes
    nodes["Target Pixel Height"].outputs[0].default_value = settings.pixel_height
    nodes["Connectivity Threshold"].outputs[0].default_value = settings.threshold
    nodes["Solid Outline"].outputs[0].default_value = float(settings.solid_outline)
    for channel, value in zip(("Red", "Green", "Blue"), settings.outline_tint):
        nodes["Outline Tint"].inputs[channel].default_value = value
    nodes["Luminance Steps"].outputs[0].default_value = max(settings.luminance_steps, 1)
    color = nodes["Outlined Color"].outputs[2] if settings.outline else nodes["Pixel Color"].outputs[0]
    quantize = nodes["Quantization Input"].inputs[0]
    if not quantize.is_linked or quantize.links[0].from_socket != color:
        tree.links.new(color, quantize)
    if settings.luminance_steps:
        color = nodes["Quantized Color"].outputs[0]
    presentation = nodes["Presentation Input"].inputs[0]
    if not presentation.is_linked or presentation.links[0].from_socket != color:
        tree.links.new(color, presentation)


def set_preview_sampling(scene, hard_edges):
    eevee = scene.eevee
    previous = scene.get(PREVIEW_SAMPLING_SNAPSHOT)
    if hard_edges:
        if previous is None:
            scene[PREVIEW_SAMPLING_SNAPSHOT] = [
                eevee.taa_samples, int(eevee.use_taa_reprojection),
            ]
        eevee.taa_samples = 1
        eevee.use_taa_reprojection = False
    elif previous is not None:
        # Preserve any sampling values the user edited while the override was active.
        if eevee.taa_samples == 1:
            eevee.taa_samples = previous[0]
        if not eevee.use_taa_reprojection:
            eevee.use_taa_reprojection = bool(previous[1])
        del scene[PREVIEW_SAMPLING_SNAPSHOT]


def update_preview_sampling(settings, _context):
    scene = settings.id_data
    effect = preview_effect(scene)
    hard_edges = (settings.preview_hard_edges and scene.render.engine == "BLENDER_EEVEE"
                  and effect is not None and effect.enable_for_preview)
    set_preview_sampling(scene, hard_edges)


def enable_preview(scene, layer):
    tree = bpy.data.node_groups.new("TA Pixel Render Preview", "CompositorNodeTree")
    previous = [getattr(layer, name) for name in PREVIEW_PASSES]
    effect = None
    try:
        for name in PREVIEW_PASSES:
            setattr(layer, name, True)
        layer.update_render_passes()
        build_preview_graph(tree, layer)
        tree[PREVIEW_TAG] = True
        tree["previous_passes"] = [int(value) for value in previous]
        effect = scene.compositor_effects.new("TA Pixel Render Preview")
        effect.node_group = tree
        effect.enable_for_render = False
        effect.enable_for_preview = True
        update_preview(scene.ta_pixel_render, None)
        update_preview_sampling(scene.ta_pixel_render, None)
    except Exception:
        set_preview_sampling(scene, False)
        if effect is not None:
            scene.compositor_effects.remove(effect)
        bpy.data.node_groups.remove(tree)
        for name, value in zip(PREVIEW_PASSES, previous):
            setattr(layer, name, value)
        layer.update_render_passes()
        raise


def disable_preview(scene):
    set_preview_sampling(scene, False)
    effect = preview_effect(scene)
    if effect is None:
        return
    tree = effect.node_group
    layer = scene.view_layers.get(tree.nodes["Viewport Passes"].layer)
    if layer is not None:
        for name, value in zip(PREVIEW_PASSES, tree["previous_passes"]):
            setattr(layer, name, bool(value))
        layer.update_render_passes()
    scene.compositor_effects.remove(effect)
    if tree.users == 0:
        bpy.data.node_groups.remove(tree)


def read_pass(directory, name, width, height):
    paths = list(directory.glob(f"{name}*.exr"))
    if len(paths) != 1:
        raise RuntimeError(f"Expected one {name} render pass, found {len(paths)}.")
    image = bpy.data.images.load(str(paths[0]), check_existing=False)
    try:
        size = tuple(image.size)
        channels = image.channels
        if size != (width, height) or channels != 4:
            raise RuntimeError(
                f"{name} pass was {size} with {channels} channels, expected {(width, height)} RGBA."
            )
        pixels = np.empty((height, width, 4), dtype=np.float32)
        image.pixels.foreach_get(pixels.ravel())
        return pixels
    finally:
        bpy.data.images.remove(image)


def capture_passes(context, directory, width, height, outline):
    scene = context.scene
    layer = context.view_layer
    render = scene.render
    overrides = {
        "resolution_x": width, "resolution_y": height, "resolution_percentage": 100,
        "use_border": False, "use_compositing": True, "use_sequencer": False,
        "use_motion_blur": False,
    }
    previous = {name: getattr(render, name) for name in overrides}
    previous_passes = (layer.use_pass_combined, layer.use_pass_position, layer.use_pass_normal)
    effects = scene.compositor_effects
    previous_active = effects.active
    previous_effects = [(effect, effect.enable_for_render) for effect in effects]
    tree = bpy.data.node_groups.new("TA Pixel Render Capture", "CompositorNodeTree")
    effect = None
    try:
        for name, value in overrides.items():
            setattr(render, name, value)
        layer.use_pass_combined = True
        layer.use_pass_position = outline
        layer.use_pass_normal = outline
        layer.update_render_passes()

        tree.interface.new_socket(name="Image", in_out="OUTPUT", socket_type="NodeSocketColor")
        output = tree.nodes.new("NodeGroupOutput")
        source = tree.nodes.new("CompositorNodeRLayers")
        source.scene = scene
        source.layer = layer.name
        tree.links.new(source.outputs["Image"], output.inputs["Image"])
        names = ("Image", "Position", "Normal") if outline else ("Image",)
        for name in names:
            file = tree.nodes.new("CompositorNodeOutputFile")
            file.directory = str(directory)
            file.file_name = f"{name}_"
            file.format.media_type = "IMAGE"
            file.format.file_format = "OPEN_EXR"
            file.format.color_mode = "RGBA"
            file.format.color_depth = "32"
            file.file_output_items.clear()
            file.file_output_items.new("RGBA", name)
            tree.links.new(source.outputs[name], file.inputs[name])

        for other, _ in previous_effects:
            other.enable_for_render = False
        effect = effects.new("TA Pixel Render Capture")
        effect.node_group = tree
        effect.enable_for_render = True
        effect.enable_for_preview = False
        camera = scene.camera.evaluated_get(context.evaluated_depsgraph_get())
        forward = np.array(-camera.matrix_world.normalized().col[2].xyz, dtype=np.float32)
        result = bpy.ops.render.render(layer=layer.name, write_still=False)
        if "FINISHED" not in result:
            raise RuntimeError("Blender cancelled the capture render.")
        return forward, [read_pass(directory, name, width, height) for name in names]
    finally:
        if effect is not None:
            effects.remove(effect)
        if previous_active is not None:
            effects.active = previous_active
        for other, enabled in previous_effects:
            other.enable_for_render = enabled
        layer.use_pass_combined, layer.use_pass_position, layer.use_pass_normal = previous_passes
        layer.update_render_passes()
        for name, value in previous.items():
            setattr(render, name, value)
        bpy.data.node_groups.remove(tree)


def render_pixel_frame(context):
    scene = context.scene
    render = scene.render
    settings = scene.ta_pixel_render
    if scene.camera is None:
        raise ValueError("Set an active scene camera before rendering.")
    if render.engine not in {"CYCLES", "BLENDER_EEVEE"}:
        raise ValueError("TA Pixel Render requires Eevee or Cycles.")
    if render.use_multiview:
        raise ValueError("Disable stereoscopy or multiview for this single-camera render.")
    if render.image_settings.file_format not in {"PNG", "OPEN_EXR"}:
        raise ValueError("Set Output Properties > File Format to PNG or OpenEXR.")
    if not settings.output_directory.strip():
        raise ValueError("Choose a pixel render output directory.")
    if settings.output_directory.startswith("//") and not bpy.data.is_saved:
        raise ValueError("Save the blend file or choose an absolute output directory.")

    directory = Path(bpy.path.abspath(settings.output_directory))
    directory.mkdir(parents=True, exist_ok=True)
    path = directory / f"pixel_{scene.frame_current:04d}{render.file_extension}"
    width, height, zoom, grid_width, grid_height = frame_size(render, settings.pixel_height)
    scale = settings.information_scale
    with TemporaryDirectory(prefix="ta-pixel-") as temporary:
        forward, passes = capture_passes(
            context, Path(temporary), grid_width * scale, grid_height * scale, settings.outline,
        )
    if settings.outline:
        color, position, normal = passes
        tint = np.array(settings.outline_tint, dtype=np.float32)
        pixel = apply_outline(color, position[..., :3], normal[..., :3], forward, scale,
                              settings.threshold, tint, settings.solid_outline)
    else:
        pixel = sample_centers(passes[0], scale).copy()
    if settings.luminance_steps:
        quantize_luminance(pixel, settings.luminance_steps)

    # Nearest-neighbor lookup crops the excess symmetrically without allocating
    # a larger intermediate image when the requested dimensions are odd.
    x = (np.arange(width) + (grid_width * zoom - width) // 2) // zoom
    y = (np.arange(height) + (grid_height * zoom - height) // 2) // zoom
    pixels = pixel[y[:, None], x[None, :]]
    image = bpy.data.images.new("TA Pixel Render", width, height, alpha=True, float_buffer=True)
    previous_dither = render.dither_intensity
    try:
        image.alpha_mode = "PREMUL"
        image.pixels.foreach_set(pixels.ravel())
        image.update()
        render.dither_intensity = 0
        image.save_render(str(path), scene=scene)
    finally:
        render.dither_intensity = previous_dither
        bpy.data.images.remove(image)
    return path


class TA_PixelRenderSettings(bpy.types.PropertyGroup):
    preview_hard_edges: BoolProperty(
        name="Hard Edges in Preview", default=True,
        description="Use one Eevee viewport sample and disable temporal reprojection during preview",
        update=update_preview_sampling,
    )
    pixel_height: IntProperty(name="Target Pixel Height", default=180, min=16, max=1080,
                              update=update_preview)
    information_scale: IntProperty(name="Information Scale", default=3, min=1, max=7,
                                   description="Surface capture scale for exported frames")
    outline: BoolProperty(name="Connectivity Outline", default=True, update=update_preview)
    threshold: FloatProperty(name="Connectivity Threshold", default=0.05, min=0, soft_max=1,
                             description="Tangent-plane tolerance in scene units",
                             update=update_preview)
    outline_tint: FloatVectorProperty(name="Outline Tint", subtype="COLOR", size=3,
                                      default=(0.0331, 0.0331, 0.0331), min=0, max=1,
                                      update=update_preview)
    solid_outline: BoolProperty(name="Solid Outline Color", default=False, update=update_preview)
    luminance_steps: IntProperty(name="Luminance Steps per Stop", default=0, min=0, max=16,
                                 description="Zero disables scene-linear luminance quantization",
                                 update=update_preview)
    output_directory: StringProperty(name="Output Directory", subtype="DIR_PATH",
                                     default="//pixel_render/")


class TA_OT_RenderPixelFrame(bpy.types.Operator):
    bl_idname = "render.ta_pixel_frame"
    bl_label = "Render Pixel Frame"
    bl_description = "Render the current camera frame and write the pixel image to disk"

    def execute(self, context):
        try:
            path = render_pixel_frame(context)
        except (ValueError, RuntimeError, OSError) as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        self.report({"INFO"}, f"Saved {path}")
        return {"FINISHED"}


class TA_OT_TogglePixelPreview(bpy.types.Operator):
    bl_idname = "render.ta_pixel_preview"
    bl_label = "Toggle Pixel Live Preview"
    bl_description = "Toggle TA Pixel Render in the Eevee viewport compositor"

    def execute(self, context):
        scene = context.scene
        if preview_effect(scene) is not None:
            disable_preview(scene)
            return {"FINISHED"}
        if scene.render.engine != "BLENDER_EEVEE":
            self.report({"ERROR"}, "Choose Eevee for viewport preview.")
            return {"CANCELLED"}
        try:
            enable_preview(scene, context.view_layer)
        except (TypeError, ValueError, KeyError, RuntimeError) as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        if context.screen is not None:
            viewports = [area for area in context.screen.areas if area.type == "VIEW_3D"]
            if viewports:
                area = max(viewports, key=lambda viewport: viewport.width * viewport.height)
                area.spaces.active.shading.use_compositor = "ALWAYS"
                area.spaces.active.shading.type = "RENDERED"
        return {"FINISHED"}


class TA_PT_PixelRender(bpy.types.Panel):
    bl_label = "TA Pixel Render"
    bl_space_type = "PROPERTIES"
    bl_region_type = "WINDOW"
    bl_context = "output"

    def draw(self, context):
        layout = self.layout
        layout.use_property_split = True
        settings = context.scene.ta_pixel_render
        live = preview_effect(context.scene) is not None
        text = "Disable Live Preview" if live else "Enable Live Preview"
        layout.operator(TA_OT_TogglePixelPreview.bl_idname, text=text, depress=live)
        layout.prop(settings, "preview_hard_edges")
        layout.prop(settings, "pixel_height")
        layout.prop(settings, "outline")
        outline = layout.column()
        outline.active = settings.outline
        outline.prop(settings, "threshold")
        outline.prop(settings, "solid_outline")
        outline.prop(settings, "outline_tint")
        layout.prop(settings, "luminance_steps")
        layout.separator()
        layout.prop(settings, "information_scale")
        layout.prop(settings, "output_directory")
        layout.operator(TA_OT_RenderPixelFrame.bl_idname)


CLASSES = (TA_PixelRenderSettings, TA_OT_RenderPixelFrame, TA_OT_TogglePixelPreview,
           TA_PT_PixelRender)


def draw_render_menu(self, context):
    self.layout.operator(TA_OT_RenderPixelFrame.bl_idname)
    self.layout.operator(TA_OT_TogglePixelPreview.bl_idname)


def register():
    for cls in CLASSES:
        bpy.utils.register_class(cls)
    bpy.types.Scene.ta_pixel_render = PointerProperty(type=TA_PixelRenderSettings)
    bpy.types.TOPBAR_MT_render.append(draw_render_menu)


def unregister():
    bpy.types.TOPBAR_MT_render.remove(draw_render_menu)
    for scene in bpy.data.scenes:
        if scene.library is None:
            disable_preview(scene)
    del bpy.types.Scene.ta_pixel_render
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)


if __name__ == "__main__":
    register()
