"""Builds rulesets/samples/c3d-utilities-template.proposals.json: proposed rules for the
C3D Utilities Template Checklist (one sheet per network). Same shape as the importer's AI output."""
import json, sys
sys.path.insert(0, __file__.rsplit('/', 1)[0])
from ksia_proposals import chk, fx, K, R  # noqa: E402  (helpers only)

def need(coll, key, desc, ex, title, sev="medium", why=None, fix_instr=None):
    """'X defined in the template' -> collection_contains with the BEP list from the profile."""
    return R(title, "civil3d", "automated", sev,
             chk("collection_contains", coll=coll, values=[f"$profile.{key}"]),
             fx("instruction", fix_instr or f"Import the missing items from the Design Styles Book / standard DWT."),
             why or f"The template's {coll} can be listed and compared with the required names.",
             [K(key, desc, ex)])

def sheet(net, code, pressure):
    t = f"template.{net}"
    rules = [
     R("Template checked against Design Styles Book and BEP", "civil3d", "manual", "high", None, fx("instruction", "Sign off after the automated style checks below pass."), "This line is the sign-off for the whole sheet."),
     R("Units metric (m / mm)", "civil3d", "automated", "high", chk("document_value", prop="LengthUnit", expected="Meters"), fx("instruction", "Drawing Settings > Units and Zone: Meters."), "Drawing units are stored in the DWT."),
     R("Coordinate system set", "civil3d", "automated", "high", chk("document_value", prop="CoordinateSystem", expected="$profile.coordinates.system"), fx("instruction", "Assign the project coordinate system in Drawing Settings."), "The zone code is stored in the DWT.", [K("coordinates.system", "Coordinate system code", "UTM84-38N")]),
     R("Reference links set up", "civil3d", "assisted", "medium", chk("collection_contains", coll="xrefs", values=[f"$profile.{t}.xrefs"]), fx("instruction", "Attach the standard reference files / data shortcut project."), "Lists xrefs and data shortcut folder; correctness of paths needs a person.", [K(f"{t}.xrefs", "Reference files the template must link", '["KSIA-Survey.dwg"]')]),
     need("layouts", f"{t}.splashLayout", "Splash screen layout name", '["00-SPLASH"]', "Splash screen layout present", "low"),
     need("styles.viewFrame", f"{t}.viewFrameStyles", "Required view frame / match line styles", '["KSIA View Frame"]', "View frame template set up"),
     need("pageSetups", f"{t}.pageSetups", "Required page setups", '["KSIA-A1-PDF"]', "Page setups (with title block and attributes)", why="Page setups and the title block block definition are listed by name; attribute content needs a glance."),
     need("plotStyles", f"{t}.plotStyles", "Required pen settings / plot style tables", '["KSIA.ctb"]', "Pen settings defined"),
     R("Line weights as per standard", "civil3d", "automated", "low", chk("layer_mapping", kind="Layer"), fx("set_property", "Set layer lineweights from the standard layer table.", prop="LineWeight"), "Each layer's lineweight is compared with the standard layer table in the profile.", [K("layers", "Standard layer table: name -> colour, linetype, lineweight", '{"C-STRM-PIPE": {"color": 5, "lineweight": 0.35}}')]),
     need("lineTypes", f"{t}.lineTypes", "Required linetypes", '["HIDDEN", "KSIA_STORM"]', "Line styles and patterns loaded", "low"),
     need("dimensionStyles", f"{t}.dimensionStyles", "Required dimension styles", '["KSIA-1-500"]', "Dimension styles (linear, angular, radial)", "low"),
     need("hatchPatterns", f"{t}.hatchPatterns", "Required hatch patterns", '["ANSI31", "KSIA_CONC"]', "Hatching and filled regions", "low"),
     need("blocks", f"{t}.legendBlocks", "Required symbol / legend blocks (general)", '["LEG-GENERAL"]', "Symbols, legends, abbreviations (general)", "low"),
     need("blocks", f"{t}.disciplineLegendBlocks", f"Required {net} symbol / legend blocks", '["LEG-STORM"]', "Symbols, legends, abbreviations (discipline)", "low"),
     need("blocks", f"{t}.northArrow", "North arrow block name", '["NORTH-ARROW"]', "North arrow", "low"),
     need("titleBlocks", f"{t}.titleBlocks", "Title block names", '["KSIA-A1-TB"]', "Title blocks"),
     need("blocks", f"{t}.blocks", "Other required blocks", '["CHAMBER-SYM"]', "Block styles defined", "low"),
     need("styles.alignment", f"{t}.alignmentStyles", "Alignment styles", '["KSIA Pipe Alignment"]', "Alignment styles"),
     need("styles.alignmentLabel", f"{t}.alignmentLabelStyles", "Alignment label styles", '["KSIA Chainage 20m"]', "Alignment label styles"),
     need("styles.profile", f"{t}.profileStyles", "Profile styles", '["KSIA Existing Ground", "KSIA Design"]', "Profile styles"),
     need("styles.profileView", f"{t}.profileViewStyles", "Profile view styles", '["KSIA Profile View 1-1000H"]', "Profile view styles"),
     need("styles.profileViewBandSet", f"{t}.bandSets", "Profile view band sets", '["KSIA Storm Bands"]', "Profile view band set"),
     need("styles.section", f"{t}.sectionStyles", "Section styles", '["KSIA Section"]', "Section styles", "low"),
     need("styles.sectionView", f"{t}.sectionViewStyles", "Section view styles", '["KSIA Section View"]', "Section view styles", "low"),
     need("partsLists", f"{t}.partsLists", f"{net} parts list names", '["KSIA Storm"]', "Parts list", "high"),
     R("Network layers and colours", "civil3d", "automated", "medium", chk("layer_mapping", kind="Layer", where={"Name": f"*{code}*"}), fx("set_property", "Correct colour/linetype from the standard layer table.", prop="Color"), "Network layer properties are compared with the standard layer table (NCS when the client has none).", [K("layers", "Standard layer table", '{"C-STRM-PIPE": {"color": 5}}')]),
     need("styles.table", f"{t}.tableStyles", "Network table styles", '["KSIA Pipe Table"]', "Network table styles", "low"),
     need("propertySets", f"{t}.propertySets", "Property set definitions (incl. COBie)", '["KSIA_Asset", "COBie_Component"]', "Property sets defined (incl. COBie)", "high"),
     need("payItems", f"{t}.payItemFile", "Pay item file / categorisation", '["KSIA_PayItems.csv"]', "Pay items loaded", "high", why="The pay item file linked to the template is readable."),
     need("styles.pipe", f"{t}.pipeStyles", "Pipe styles", '["KSIA Storm Pipe"]', "Pipe styles, layers and colours"),
     need("styles.pipeLabel", f"{t}.pipeLabelStyles", "Pipe label styles incl. crossings", '["KSIA Pipe Label", "KSIA Crossing"]', "Pipe label styles (incl. crossings)"),
     need("styles.table", f"{t}.pipeTableStyles", "Pipe table / schedule styles", '["KSIA Pipe Schedule"]', "Pipe table / schedule styles", "low"),
     need("pipeRules", f"{t}.pipeRules", "Pipe rule sets", '["KSIA Storm Pipe Rules"]', "Pipe rules", "high"),
     need("styles.structure", f"{t}.chamberStyles", "Chamber (structure) styles", '["KSIA Manhole"]', "Chamber styles"),
     need("styles.structureLabel", f"{t}.chamberLabelStyles", "Chamber label styles", '["KSIA MH Label"]', "Chamber label styles"),
     need("styles.table", f"{t}.chamberTableStyles", "Chamber table / schedule styles", '["KSIA MH Schedule"]', "Chamber table / schedule styles", "low"),
     need("structureRules", f"{t}.chamberRules", "Chamber (structure) rule sets", '["KSIA MH Rules"]', "Chamber rules", "high"),
    ]
    if pressure:
        rules += [
         need("styles.fitting", f"{t}.fittingStyles", "Pressure fitting styles", '["KSIA Fitting"]', "Fitting styles"),
         need("styles.appurtenance", f"{t}.appurtenanceStyles", "Appurtenance styles", '["KSIA Valve"]', "Appurtenance styles"),
        ]
    rules += [
     R("Parts list names follow convention", "civil3d", "automated", "medium", chk("property_pattern", kind="PartsList", prop="Name", pattern="$profile.naming.partsList"), fx("rename", "Rename the parts list.", template="$profile.naming.partsListTemplate"), "Parts list names are listed.", [K("naming.partsList", "Regex for parts list names", "^KSIA [A-Za-z ]+$"), K("naming.partsListTemplate", "Parts list name template", "KSIA {Network}")]),
     R("Network naming template", "civil3d", "automated", "medium", chk("property_pattern", kind="NameTemplate", where={"ObjectType": "PipeNetwork" if not pressure else "PressureNetwork"}, prop="Template", pattern="$profile.naming.pipeNetworkTemplatePattern"), fx("set_property", "Set the network name format in the template's command settings.", prop="Template", value="$profile.naming.pipeNetworkTemplate"), "In a template the network naming template (command settings) is what can be checked.", [K("naming.pipeNetworkTemplatePattern", "Regex the network name template must match", "^" + code + "-NET-.+$"), K("naming.pipeNetworkTemplate", "Network name template to set", f"{code}-NET-<[Next Counter(CP)]>")]),
     R("Schedule / table names follow convention", "civil3d", "automated", "low", chk("property_pattern", kind="Style", where={"StyleType": "Table"}, prop="Name", pattern="$profile.naming.table"), fx("rename", "Rename the table style.", template="$profile.naming.tableTemplate"), "Table style names are listed.", [K("naming.table", "Regex for table/schedule names", "^KSIA .+ (Table|Schedule)$"), K("naming.tableTemplate", "Table name template", "KSIA {Object} Schedule")]),
     R("Object (part) naming template", "civil3d", "automated", "medium", chk("property_pattern", kind="NameTemplate", where={"ObjectType": "Pipe" if not pressure else "PressurePipe"}, prop="Template", pattern="$profile.naming.pipeTemplatePattern"), fx("set_property", "Set the pipe / structure name format in the template's command settings.", prop="Template", value="$profile.naming.pipeTemplate"), "In a template the part naming templates are what can be checked.", [K("naming.pipeTemplatePattern", "Regex the pipe name template must match", "^" + code + "-P-.+$"), K("naming.pipeTemplate", "Pipe name template to set", f"{code}-P-<[Next Counter(CP)]>")]),
     R("Alignment naming template", "civil3d", "automated", "medium", chk("property_pattern", kind="NameTemplate", where={"ObjectType": "Alignment"}, prop="Template", pattern="$profile.naming.alignmentTemplatePattern"), fx("set_property", "Set the alignment name format in command settings.", prop="Template", value="$profile.naming.alignmentTemplate"), "The alignment naming template is stored in the template.", [K("naming.alignmentTemplatePattern", "Regex the alignment name template must match", "^" + code + "-AL-.+$"), K("naming.alignmentTemplate", "Alignment name template to set", f"{code}-AL-<[Next Counter(CP)]>")]),
     R("Profile naming template", "civil3d", "automated", "medium", chk("property_pattern", kind="NameTemplate", where={"ObjectType": "Profile"}, prop="Template", pattern="$profile.naming.profileTemplatePattern"), fx("set_property", "Set the profile name format in command settings.", prop="Template", value="$profile.naming.profileTemplate"), "The profile naming template is stored in the template.", [K("naming.profileTemplatePattern", "Regex the profile name template must match", "^<\\[Alignment Name.*"), K("naming.profileTemplate", "Profile name template to set", "<[Alignment Name(CP)]>-<[Profile Type(CP)]>")]),
     R("Material names follow convention", "civil3d", "automated", "low", chk("property_pattern", kind="Material", prop="Name", pattern="$profile.naming.material"), fx("rename", "Rename the material in the parts list / material list.", template="$profile.naming.materialTemplate"), "Part material names are readable.", [K("naming.material", "Regex for material names", "^(PVC|HDPE|DI|RCP)( .+)?$"), K("naming.materialTemplate", "Material name template", "{Code} {Description}")]),
     R("NWC export settings", "civil3d", "manual", "medium", None, fx("instruction", "Check NWC export options against the standard."), "NWC options are stored per user, not in the DWT."),
     R("Revizto export settings", "civil3d", "manual", "low", None, fx("instruction", "Check Revizto export settings."), "Revizto settings are outside the DWT."),
     R("IFC export settings", "civil3d", "manual", "medium", None, fx("instruction", "Check IFC export settings / property set mapping."), "IFC export options are outside the DWT; property sets are covered above."),
    ]
    return rules

def uses_for(rule):
    t = rule["title"]
    if t in ("Splash screen layout present", "View frame template set up", "Page setups (with title block and attributes)", "Pen settings defined", "Title blocks"):
        return ["drawingProduction"]
    if t in ("NWC export settings", "Revizto export settings"):
        return ["3dCoordination"]
    if t == "IFC export settings":
        return ["openBimExchange"]
    if t == "Pay items loaded":
        return ["5d"]
    return []

storm = sheet("storm", "ST", False)
potable = sheet("potable", "PW", True)
assert len(storm) == 47, len(storm)
assert len(potable) == 49, len(potable)
out = {"Storm": {"rules": [dict(itemIndex=i, **r, bimUses=uses_for(r)) for i, r in enumerate(storm)]},
       "Potable": {"rules": [dict(itemIndex=i, **r, bimUses=uses_for(r)) for i, r in enumerate(potable)]}}
json.dump(out, open(sys.argv[1], "w"), indent=1)
print("ok")
