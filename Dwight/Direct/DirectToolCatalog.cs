using System;
using System.Collections.Generic;
using System.Linq;
using Dwight.Agent;

namespace Dwight.Direct
{
  /// <summary>
  /// THE DIRECT TOOLS (ADR-111, Brief FX): full control of Grasshopper for an agent that brings its own human in the loop -
  /// Claude Code mode's Build and any MCP client. No card, no region, no scope, no cap on count. What stays is what costs
  /// the agent nothing: the UI thread, one undo record per changing call, what changed and any error returned, a history
  /// row, and only installed components (ADR-034).
  ///
  /// GH-free: names, descriptions and schemas only, so the published surface is asserted without Grasshopper. The
  /// applier is <c>GhDirect</c>. Ids are the same short integers the catalogue's reads hand out (one id space per
  /// document), so a `get_overview` id and a `gh_` id name the same component.
  /// </summary>
  internal static class DirectToolCatalog
  {
    public const string Prefix = "gh_";

    public const string ReadDocument = "gh_read_document";
    public const string FindComponents = "gh_find_components";
    public const string AddComponents = "gh_add_components";
    public const string Connect = "gh_connect";
    public const string Disconnect = "gh_disconnect";
    public const string SetInputs = "gh_set_inputs";
    public const string Delete = "gh_delete";
    public const string Move = "gh_move";
    public const string Group = "gh_group";
    public const string Arrange = "gh_arrange";
    public const string AddScript = "gh_add_script";
    public const string EditScript = "gh_edit_script";
    public const string Solve = "gh_solve";
    public const string Verify = "gh_verify";
    public const string Data = "gh_data";
    public const string Trace = "gh_trace";
    public const string SetProperties = "gh_set_properties";
    public const string Replace = "gh_replace";
    public const string RunPython = "gh_run_python";
    public const string RunCSharp = "gh_run_csharp";
    public const string Documents = "gh_documents";
    public const string RhRead = "rh_read";
    public const string RhCommand = "rh_command";
    public const string RhBake = "rh_bake";
    public const string RhUnbake = "rh_unbake";
    public const string RhReference = "rh_reference";
    public const string RhCapture = "rh_capture";
    public const string RhRunCSharp = "rh_run_csharp";
    public const string Checkpoint = "dw_checkpoint";
    public const string Rollback = "dw_rollback";
    public const string Compare = "dw_compare";
    public const string Test = "gh_test";
    public const string Sweep = "gh_sweep";
    public const string Diagnose = "dw_diagnose";
    public const string Geometry = "dw_geometry";
    public const string Show = "gh_show";
    public const string Guide = "dw_guide";
    public const string Memory = "dw_memory";

    /// <summary>Dwight's own tools (checkpoints and Compare) carry this prefix (v1.1 direction, section 2).</summary>
    public const string DwightPrefix = "dw_";

    /// <summary>Checkpoints kept per definition for the session (the oldest goes first); items an output signature reads; steps a sweep takes.</summary>
    public const int MaxCheckpoints = 30, MaxSignatureItems = 5000, MaxSweepSteps = 25;

    /// <summary>rh_capture's largest side, in pixels.</summary>
    public const int MaxCaptureSide = 4000;

    /// <summary>The Rhino tools' prefix. They run with no Grasshopper document open (v1.1 step 3).</summary>
    public const string RhinoPrefix = "rh_";

    /// <summary>rh_read's page, by default and at most.</summary>
    public const int DefaultRhinoLimit = 100, MaxRhinoLimit = 500;

    /// <summary>rh_command's watchdog: how often it looks for a dialog, and how long a command may hold Rhino before it is reported
    /// as waiting for input or still working.</summary>
    public const int CommandPollMs = 500, CommandWaitMs = 15_000;

    /// <summary>The most objects one read returns; past it the read says it was cut and how to ask for the rest by id.</summary>
    public const int MaxReadObjects = 400;

    /// <summary>The most components, wires or settings one call carries. A bound on one call's size, not on what can be built.</summary>
    public const int MaxItemsPerCall = 200;

    /// <summary>gh_data's page size, by default and at most; gh_trace's depth, by default and at most.</summary>
    public const int DefaultDataLimit = 50, MaxDataLimit = 500, DefaultTraceDepth = 30, MaxTraceDepth = 200;

    /// <summary>gh_data lists at most this many branches in one reply; the rest are counted (Brief GH).</summary>
    public const int MaxDataBranches = 100;

    /// <summary>The most checks one gh_verify call holds.</summary>
    public const int MaxVerifyChecks = 100;

    /// <summary>The most matches one search returns.</summary>
    public const int MaxFindResults = 30;

    private static List<ToolDescriptor> _all;

    /// <summary>The tools this Rhino can run. Rhino 7 has no Python 3 (port phase 2): gh_run_python is left out rather than
    /// served to fail, and gh_add_script offers C# only.</summary>
    public static IReadOnlyList<ToolDescriptor> All() =>
      _all ?? (_all = Build().Where(d => Dwight.Llm.RhinoHost.HasPython3 || d.Name != RunPython).ToList());

    public static bool Knows(string name) =>
      !string.IsNullOrWhiteSpace(name) && All().Any(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));

    public static ToolDescriptor Find(string name) =>
      string.IsNullOrWhiteSpace(name) ? null : All().FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Does the call change the document or run the solution? Such calls run one at a time.</summary>
    public static bool Acts(string name)
    {
      var d = Find(name);
      return d != null && (d.Mutates || d.Solves);
    }

    // ---- the shared schema pieces -------------------------------------------------------------------------------

    private static System.Text.Json.Nodes.JsonObject PortRefSchema(string description, bool allowNew)
    {
      var props = Sch.Props(("id", Sch.Int("An existing component or parameter, by id from gh_read_document or any read.")));
      if (allowNew) props["new"] = Sch.Int("A component added in THIS call, by its index in \"components\" (0 is the first).");
      props["port"] = new System.Text.Json.Nodes.JsonObject
      {
        ["type"] = new System.Text.Json.Nodes.JsonArray("string", "integer"),
        ["description"] = "The input or output, by name, nickname or 0-based index. Omit for a standalone parameter such as a " +
                          "Number Slider or Panel, which has one output.",
      };
      return Sch.Sub(description, props);
    }

    private static System.Text.Json.Nodes.JsonObject ValueSchema() => new System.Text.Json.Nodes.JsonObject
    {
      ["type"] = new System.Text.Json.Nodes.JsonArray("number", "string", "boolean", "array"),
      ["items"] = new System.Text.Json.Nodes.JsonObject { ["type"] = new System.Text.Json.Nodes.JsonArray("number", "string", "boolean") },
      ["description"] = "Stored data: a number, text or true/false, or an array of them for several items. Set on a parameter " +
                        "(Number, Integer, Text, Boolean, Boolean Toggle) or on a component's input, where it is used when nothing is wired in. " +
                        "A vector, point or plane is given as text Grasshopper parses, e.g. \"0,0,5\"; a bare number does not become a vector " +
                        "(Grasshopper refuses that conversion too).",
    };

    private static System.Text.Json.Nodes.JsonObject SliderSchema() => Sch.Sub(
      "A Number Slider's min, max and value together, and optional rounding (float, integer, even, odd).", Sch.Props(
        ("min", Sch.Num()), ("max", Sch.Num()), ("value", Sch.Num()),
        ("rounding", Sch.Enum("Omit for float, or the slider's current rounding when changing one.", "float", "integer", "even", "odd")),
        ("decimals", Sch.Int("For a float slider: decimal places (default 3, or more when the numbers need it; at most 6)."))),
      "min", "max", "value");

    private static System.Text.Json.Nodes.JsonObject WireSchema(bool allowNew) => Sch.Sub("One wire, from an output to an input.", Sch.Props(
      ("from", PortRefSchema("The output the data comes from.", allowNew)),
      ("to", PortRefSchema("The input it goes into.", allowNew))), "from", "to");

    private static List<ToolDescriptor> Build() => new List<ToolDescriptor>
    {
      new ToolDescriptor
      {
        Name = ReadDocument,
        InputSchema = Sch.Object(Sch.Props(
          ("ids", Sch.Arr(Sch.Int(), "Only these ids. Omit for the whole document (up to " + MaxReadObjects + " objects).")),
          ("selection", Sch.Bool("Only what the person has selected on the canvas (default false).")),
          ("detail", Sch.Enum("\"full\" (default) or \"concise\": concise gives each object's id, type, nickname, wires and " +
                              "messages without stored values, script source or item counts, for a quick map of a large definition.", "full", "concise")),
          ("view", Sch.Enum("What to read. \"objects\" (default): the components and parameters as above. \"regions\": Dwight's reading of the " +
                            "definition as regions with labels and the flow between them, a map for explaining a large definition (region ids last " +
                            "until the canvas changes). \"region\": one region's components and wires, by \"id\" from \"regions\". \"cluster\": " +
                            "what is inside a Cluster component, by its \"id\". \"layout\": the canvas layout as facts (groups, overlaps, " +
                            "backward wires). \"session\": the document units, the installed plugins and whether the file is saved.",
                            "objects", "regions", "region", "cluster", "layout", "session")),
          ("id", Sch.Int("For view \"region\" a region id; for view \"cluster\" the cluster component's id.")))),
        Description = "Read the open Grasshopper definition: every component and parameter with its id, type, nickname, " +
                      "position, inputs (with what feeds each, and stored values), outputs, held state (slider, panel, toggle), " +
                      "runtime errors and warnings, and the groups. Narrow it to ids or to the person's selection, or ask for the " +
                      "concise form. Other views give the regions map, one region, a cluster's inside, the layout, or the session facts. " +
                      "Changes nothing. Ids stay stable for this document.",
      },
      new ToolDescriptor
      {
        Name = FindComponents,
        InputSchema = Sch.Object(Sch.Props(
          ("query", Sch.Str("Words to look for in the name, category, subcategory or description, e.g. \"loft\" or \"divide curve\".")),
          ("limit", Sch.Int("At most this many results (default 15, at most " + MaxFindResults + ").")),
          ("types", Sch.Arr(Sch.Str("A component type name, bare or qualified as Category > SubCategory > Name."),
            "Instead of a search, look up these exact type names (up to 25): each one's description, qualified form and real input " +
            "and output names. Send this or \"query\"."))) ),
        Description = "Search the components installed in this Grasshopper (core and plugins) and return each match's name, " +
                      "the qualified form to use when a name is shared, its category and description. Use it before adding " +
                      "anything you are not sure is installed. With \"types\" it looks exact names up instead and gives their ports, so " +
                      "you wire by real port names; a bare name shared by several components comes back with each qualified form. Changes nothing.",
      },
      new ToolDescriptor
      {
        Name = Data,
        InputSchema = Sch.Object(Sch.Props(
          ("id", Sch.Int("The component or parameter.")),
          ("port", new System.Text.Json.Nodes.JsonObject
            {
              ["type"] = new System.Text.Json.Nodes.JsonArray("string", "integer"),
              ["description"] = "The port, by name, nickname or 0-based index. Omit for a parameter or a component with one port on that side.",
            }),
          ("side", Sch.Enum("\"output\" (default) or \"input\".", "output", "input")),
          ("branch", Sch.Str("Only this branch, as a path such as \"{0}\" or \"{0;2}\". Omit for every branch.")),
          ("start", Sch.Int("Skip this many items (across the branches given), for the next page.")),
          ("limit", Sch.Int("At most this many items (default " + DefaultDataLimit + ", at most " + MaxDataLimit + ")."))), "id"),
        Description = "Read the values on one port as the last solution left them: the tree's branches with their paths and item " +
                      "counts, and the items as text (a number, a point's coordinates, a curve's kind and length), paged. Use it to see " +
                      "what a component actually produced. Changes nothing and does not solve; call gh_solve first if the definition changed.",
      },
      new ToolDescriptor
      {
        Name = Trace,
        InputSchema = Sch.Object(Sch.Props(
          ("id", Sch.Int("Where to start.")),
          ("direction", Sch.Enum("\"upstream\" (default): what feeds it, nearest first, with the first object that reports an error " +
                                 "or warning; \"downstream\": everything its outputs reach.", "upstream", "downstream")),
          ("depth", Sch.Int("How many wires deep to follow (default " + DefaultTraceDepth + ", at most " + MaxTraceDepth + ")."))), "id"),
        Description = "Follow the wires from one object. Upstream it lists every object that feeds it, nearest first, each with its " +
                      "distance, errors and warnings, and names the nearest one with an error (else a warning) as firstFault: the place " +
                      "to look first when an output is wrong. Downstream it lists everything a change here reaches. Changes nothing.",
      },
      new ToolDescriptor
      {
        Name = AddComponents, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(
          ("components", Sch.Arr(Sch.Sub("One component to place.", Sch.Props(
            ("type", Sch.Str("The installed component's name, or its qualified form \"Category > Subcategory > Name\" when the name is shared.")),
            ("nickname", Sch.Str("Optional nickname shown on the canvas.")),
            ("x", Sch.Num("Optional canvas position. Omit both x and y to place it beside what is there.")),
            ("y", Sch.Num()),
            ("slider", SliderSchema()),
            ("text", Sch.Str("A Panel's text.")),
            ("value", ValueSchema())), "type"), "The components to add, in order. Up to " + MaxItemsPerCall + ".")),
          ("wires", Sch.Arr(WireSchema(true), "Optional wires to make in the same call, between new components (\"new\") or existing ones (\"id\")."))),
          "components"),
        Description = "Add any number of installed components to the canvas in ONE call, with optional nicknames, positions, " +
                      "starting values (a slider's domain and value, a panel's text, a parameter's stored data) and the wires " +
                      "between them or to existing components. All of it is one Ctrl-Z. Returns each new component's id with its " +
                      "inputs and outputs, so later calls can wire to them. A name that is not installed is refused with the nearest installed names.",
      },
      new ToolDescriptor
      {
        Name = Connect, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(("wires", Sch.Arr(WireSchema(false), "The wires to add. Up to " + MaxItemsPerCall + "."))), "wires"),
        Description = "Add wires between existing outputs and inputs, any number in one call, as one Ctrl-Z. An input keeps its " +
                      "other wires; a wire that is already there is reported, not doubled.",
      },
      new ToolDescriptor
      {
        Name = Disconnect, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(
          ("wires", Sch.Arr(WireSchema(false), "The wires to remove, each named by both ends.")),
          ("inputs", Sch.Arr(PortRefSchema("An input whose every wire is removed.", false), "Optional: inputs to clear completely."))) ),
        Description = "Remove wires, any number in one call, as one Ctrl-Z: each named by its two ends, or every wire into an input.",
      },
      new ToolDescriptor
      {
        Name = SetInputs, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(("settings", Sch.Arr(Sch.Sub("One setting.", Sch.Props(
          ("id", Sch.Int("The component or parameter.")),
          ("port", Sch.Str("For a component's input: its name, nickname or index. Omit for a slider, panel, toggle or parameter.")),
          ("slider", SliderSchema()),
          ("text", Sch.Str("A Panel's text.")),
          ("toggle", Sch.Bool("A Boolean Toggle's state.")),
          ("value", ValueSchema())), "id"), "The settings to apply. Up to " + MaxItemsPerCall + "."))), "settings"),
        Description = "Set values, any number in one call, as one Ctrl-Z: a Number Slider's domain and value, a Panel's text, a " +
                      "Boolean Toggle, a parameter's stored data, or the stored value of a component's input (used when nothing is wired in).",
      },
      new ToolDescriptor
      {
        Name = SetProperties, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(("settings", Sch.Arr(Sch.Sub("One object, or one of its ports, and what to change. Give at least one change.", Sch.Props(
          ("id", Sch.Int("The component or parameter.")),
          ("port", new System.Text.Json.Nodes.JsonObject
            {
              ["type"] = new System.Text.Json.Nodes.JsonArray("string", "integer"),
              ["description"] = "The port, by name, nickname or 0-based index. Name it to change one input or output (nickname, mapping, simplify, reverse); omit to change the object itself.",
            }),
          ("side", Sch.Enum("Which side \"port\" is on. Needed when an input and an output share the name (Series' \"S\" is both its Start input and its output); an index counts inputs first.", "input", "output")),
          ("nickname", Sch.Str("The new nickname, shown on the canvas.")),
          ("mapping", Sch.Enum("The port's data mapping.", "none", "flatten", "graft")),
          ("simplify", Sch.Bool("Simplify the port's tree paths.")),
          ("reverse", Sch.Bool("Reverse the port's lists.")),
          ("enabled", Sch.Bool("false disables the component (it stops solving); true enables it. The whole object only.")),
          ("preview", Sch.Bool("Show or hide the object's geometry preview in Rhino. The whole object only."))), "id"),
          "The changes. Up to " + MaxItemsPerCall + "."))), "settings"),
        Description = "Change how components and ports behave, any number in one call, as one Ctrl-Z: nicknames (of an object " +
                      "or a port), a port's data mapping (flatten, graft or none), simplify and reverse, and an object's enabled state " +
                      "and preview. Values are gh_set_inputs' job.",
      },
      new ToolDescriptor
      {
        Name = Replace, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(
          ("id", Sch.Int("The component or parameter to replace.")),
          ("type", Sch.Str("The installed component to put in its place, by name or \"Category > Subcategory > Name\".")),
          ("keepNickname", Sch.Bool("Carry the old nickname over (default true)."))), "id", "type"),
        Description = "Swap one component for another installed one in the same place, keeping its wires: each wire moves to the " +
                      "new port with the same name, else the same nickname, else the same position when the port counts match. " +
                      "Wires with no matching port are listed as dropped. One Ctrl-Z puts the old one back with every wire.",
      },
      new ToolDescriptor
      {
        Name = Delete, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(("ids", Sch.Arr(Sch.Int(), "The components, parameters or groups to remove."))), "ids"),
        Description = "Remove components, parameters or groups by id, as one Ctrl-Z. Their wires go with them.",
      },
      new ToolDescriptor
      {
        Name = Move, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(("moves", Sch.Arr(Sch.Sub("One move.", Sch.Props(
          ("id", Sch.Int()), ("x", Sch.Num()), ("y", Sch.Num())), "id", "x", "y"), "Where each component goes, in canvas units."))), "moves"),
        Description = "Move components to canvas positions, any number in one call, as one Ctrl-Z.",
      },
      new ToolDescriptor
      {
        Name = Arrange, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(
          ("ids", Sch.Arr(Sch.Int(), "Only these components (a group id stands for its members).")),
          ("selection", Sch.Bool("With no \"ids\": arrange what the user has selected. With neither, the whole canvas.")),
          ("mode", Sch.Enum("flow (default): columns left to right so every wire runs forward, inputs in a column at the left. " +
                            "compact, hchain, vertical, grid: the cluster arrangements Reorganise also offers.",
                            "flow", "compact", "hchain", "vertical", "grid")),
          ("groups", Sch.Enum("keep (default): each Grasshopper group stays together and its notes move with it. ignore: lay out as if ungrouped.",
                              "keep", "ignore")),
          ("inputsColumn", Sch.Bool("Flow only: put sliders, toggles and other unwired inputs in one column at the left (default: the user's setting).")),
          ("dryRun", Sch.Bool("Work out the arrangement and return its metrics without moving anything.")))),
        Description = "Tidy the layout of components already on the canvas with Reorganise's layout engine, as one Ctrl-Z. Moves only: " +
                      "creates, names, groups and rewires nothing, and refuses if a move would change what the definition computes. " +
                      "Returns wires, backward wires, crossings, total wire length and size before and after. Use it after building.",
      },
      new ToolDescriptor
      {
        Name = Group, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(
          ("ids", Sch.Arr(Sch.Int(), "The components to group.")),
          ("name", Sch.Str("The group's name, shown on the canvas.")),
          ("colour", Sch.Str("Optional colour as #RRGGBB or #AARRGGBB."))), "ids"),
        Description = "Put components in a new named group, as one Ctrl-Z. Returns the group's id.",
      },
      new ToolDescriptor
      {
        Name = AddScript, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(
          ("language", Dwight.Llm.RhinoHost.HasPython3 ? Sch.Enum("The script's language.", "csharp", "python")
                                                       : Sch.Enum("The script's language. This Rhino has no Python 3.", "csharp")),
          ("source", Sch.Str("The whole source. C#: statements as Rhino 8's C# component runs them, with any `using` lines at the top; inputs arrive as object, so convert (System.Convert.ToDouble(x)). Python 3: the script, reading inputs and assigning outputs by name.")),
          ("inputs", Sch.Arr(Sch.Sub("One input.", Sch.Props(
            ("name", Sch.Str("The variable name the source uses.")),
            ("access", Sch.Enum("Optional, item by default.", "item", "list", "tree"))), "name"), "The inputs, in order.")),
          ("outputs", Sch.Arr(Sch.Str(), "The output variable names, in order.")),
          ("nickname", Sch.Str()), ("x", Sch.Num()), ("y", Sch.Num())), "language", "source"),
        Description = "Place a C# or Python 3 script component with its source, inputs and outputs, as one Ctrl-Z. Returns its id " +
                      "and ports so it can be wired. Call gh_solve afterwards to see whether it compiles and runs.",
      },
      new ToolDescriptor
      {
        Name = EditScript, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(
          ("id", Sch.Int("An existing C# or Python script component.")),
          ("source", Sch.Str("The whole new source. May be omitted when only the ports change.")),
          ("inputs", Sch.Arr(Sch.Sub("One input.", Sch.Props(
            ("name", Sch.Str("The variable name the source uses.")),
            ("access", Sch.Enum("Optional, item by default.", "item", "list", "tree"))), "name"),
            "Optional: the script's whole new input list, in order. Give it to add, remove, rename or re-type inputs.")),
          ("outputs", Sch.Arr(Sch.Str(), "Optional: the script's whole new output names, in order."))), "id"),
        Description = "Change an existing script component, as one Ctrl-Z. With only \"source\", the source is replaced and the ports " +
                      "and id are kept. With \"inputs\" or \"outputs\", the script is rebuilt with those ports in the same place: wires " +
                      "stay on ports whose names survive, a removed port's wires go and are listed, the id changes (the answer gives the " +
                      "new one), and inputs not listed are item access. Call gh_solve to see the result.",
      },
      new ToolDescriptor
      {
        Name = Solve, Solves = true,
        InputSchema = Sch.Object(Sch.Props(
          ("fresh", Sch.Bool("Re-solve the WHOLE definition from scratch and time it: adds solveMs (wall time) and the ten slowest components " +
                             "by their own compute time. Use it before and after a change meant to make the definition faster. Default false.")))),
        Description = "Run the definition and return what it reports: every component's runtime errors and warnings, and a short " +
                      "summary of what each output holds. With fresh, it re-solves everything and times it. Changes nothing in the definition.",
      },
      new ToolDescriptor
      {
        Name = Verify, Solves = true,
        InputSchema = Sch.Object(Sch.Props(("checks", Sch.Arr(Sch.Sub("What one output should hold. Every expectation is optional; " +
          "with none, the check still requires the component to have no runtime errors.", Sch.Props(
            ("id", Sch.Int("The component or parameter, by id.")),
            ("port", new System.Text.Json.Nodes.JsonObject
            {
              ["type"] = new System.Text.Json.Nodes.JsonArray("string", "integer"),
              ["description"] = "The output, by name, nickname or 0-based index. Omit for a parameter or a component with one output.",
            }),
            ("count", Sch.Int("Exactly this many items.")),
            ("minCount", Sch.Int("At least this many items.")),
            ("maxCount", Sch.Int("At most this many items.")),
            ("branches", Sch.Int("Exactly this many branches in the data tree.")),
            ("type", Sch.Str("Every item is of this type, e.g. \"Curve\", \"Brep\", \"Point\", \"Number\", \"Mesh\". \"Curve\" also accepts Line, Arc, Circle, Polyline and Rectangle items; \"Number\" also accepts Integer.")),
            ("min", Sch.Num("No number below this.")),
            ("max", Sch.Num("No number above this.")),
            ("noNulls", Sch.Bool("No null items (default false).")),
            ("noErrors", Sch.Bool("The component reports no runtime errors (default true).")),
            ("noWarnings", Sch.Bool("The component reports no runtime warnings (default false)."))), "id"),
          "One entry per output to check. Up to " + MaxVerifyChecks + "."))), "checks"),
        Description = "Run the definition, then check outputs against what you expect: item count, branches, type, a number range, " +
                      "no nulls, no errors or warnings. Returns a verdict and, for each check, pass or fail with what was found. " +
                      "Call it after every change, with the expectations you formed before making it. Changes nothing in the definition.",
      },
      new ToolDescriptor
      {
        Name = RunPython, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(
          ("source", Sch.Str("Python 3 to run in Rhino. `ghdoc` is the open Grasshopper document and `rhdoc` the Rhino document; Rhino, Grasshopper and System are imported.")),
          ("purpose", Sch.Str("A few words for the undo entry and the history row, e.g. \"rename the outputs\"."))), "source", "purpose"),
        Description = "Run Python 3 in Rhino against the open documents, for anything the other gh_ tools do not cover. Returns " +
                      "what it printed, its error if it raised, and what changed on the canvas. One Ctrl-Z removes what it ADDED " +
                      "to the canvas; other changes it makes are not on Grasshopper's undo stack.",
      },
      new ToolDescriptor
      {
        Name = RunCSharp, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(
          ("source", Sch.Str("C# statements to run in Rhino (no class or Main). `ghdoc` is the open Grasshopper document, `rhdoc` the Rhino " +
                             "document, and Print(x) or Console.WriteLine writes to the result. System, System.Linq, System.Collections.Generic, " +
                             "Rhino, Rhino.Geometry, Grasshopper and Grasshopper.Kernel (.Data, .Types) are imported; put any other `using` lines first. " +
                             "On Rhino 7 the compiler is C# 5.")),
          ("purpose", Sch.Str("A few words for the undo entry and the history row, e.g. \"add a panel per output\"."))), "source", "purpose"),
        Description = "Run C# statements in Rhino against the open documents, for anything the other gh_ tools do not cover. Returns " +
                      "what it printed, the compile error or exception with the line of your source, and what changed on the canvas. " +
                      "One Ctrl-Z removes what it ADDED to the canvas; do not record undo events yourself. Every run compiles afresh " +
                      "(about half a second).",
      },
      new ToolDescriptor
      {
        Name = Documents, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(
          ("action", Sch.Str("list (default), new, switch, open, save or saveAs.")),
          ("index", Sch.Int("For switch, save and saveAs: the definition's index from list. Default: the active one.")),
          ("path", Sch.Str("For open and saveAs: a full path ending in .gh or .ghx.")),
          ("overwrite", Sch.Bool("For saveAs: replace a file already at the path. Only when the person said so."))), null),
        Description = "List the open Grasshopper definitions, open a new one, switch the active one, open a file, or save. Works with no " +
                      "definition open. Save, saveAs and open only when the person asked for it in this conversation.",
      },
      new ToolDescriptor
      {
        Name = RhRead,
        InputSchema = Sch.Object(Sch.Props(
          ("selection", Sch.Bool("Only what is selected in Rhino.")),
          ("ids", Sch.Arr(Sch.Str("A Rhino object id from an earlier rh_read or rh_command, e.g. \"r12\"."), "Only these objects.")),
          ("type", Sch.Str("Only this type: " + string.Join(", ", RhinoReachCore.Kinds) + ".")),
          ("layer", Sch.Str("Only objects on this layer (full path, e.g. \"Walls::Exterior\") or its sublayers.")),
          ("name", Sch.Str("Only objects whose name contains this.")),
          ("layers", Sch.Bool("Include the layer table, with each layer's object count and colour (it comes by default on an unfiltered read).")),
          ("start", Sch.Int("Skip this many matches (paging).")),
          ("limit", Sch.Int("At most this many objects (default " + DefaultRhinoLimit + ", at most " + MaxRhinoLimit + ")."))), null),
        Description = "Read the Rhino document as data: its units and tolerances, and objects by selection, id, type, layer or name, each " +
                      "with an id (r1, r2, ...), its type, layer, name, bounding box, user text and a few facts (a curve's length, " +
                      "a brep's faces and whether it is solid, a mesh's counts, a text's words). Works with no Grasshopper definition open.",
      },
      new ToolDescriptor
      {
        Name = RhCommand, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(
          ("command", Sch.Str("A Rhino command line in scriptable form, e.g. \"-_Box 0,0,0 10,10,0 5\" or \"-_Layer _New Walls _Enter\". " +
                              "Prefix with - so no dialog opens, give every option, and end prompts with _Enter.")),
          ("personApproved", Sch.Bool("True only after the person said yes to a command on the ask-first list."))), "command"),
        Description = "Run a Rhino command in this Rhino, as if typed at the command line. Returns whether it completed, the objects it " +
                      "added (with ids for rh_read), deleted or changed, and what it printed. A command that opens a dialog or waits at " +
                      "the command line is reported, not waited on: then stop and tell the person. A few commands (delete, purge, save, " +
                      "export, open, new, close, exit, as the person set them) are refused until the person says yes. Rhino's Undo reverses it. " +
                      "Works with no Grasshopper definition open.",
      },
      new ToolDescriptor
      {
        Name = RhRunCSharp, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(
          ("source", Sch.Str("C# statements to run in Rhino (no class or Main). `rhdoc` is the Rhino document, `ghdoc` the open Grasshopper " +
                             "document or null, and Print(x) or Console.WriteLine writes to the result. System, System.Linq, " +
                             "System.Collections.Generic, Rhino and Rhino.Geometry are imported; put any other `using` lines first. " +
                             "On Rhino 7 the compiler is C# 5.")),
          ("purpose", Sch.Str("A few words for Rhino's undo entry, e.g. \"array the columns\"."))), "source", "purpose"),
        Description = "Run C# statements against the Rhino document, for Rhino work the rh_ tools and commands do not cover (geometry, " +
                      "layers, attributes, user text, views). Works with no Grasshopper definition open. Returns what it printed, the " +
                      "compile error or exception with the line of your source, and the Rhino objects it added (with ids for rh_read), " +
                      "deleted or changed. The whole run is one Rhino Undo. For changes to the Grasshopper canvas use gh_run_csharp.",
      },
      new ToolDescriptor
      {
        Name = RhBake, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(
          ("ids", Sch.Arr(Sch.Int("A component or parameter id on the canvas."), "What to bake: every output of a component, or a parameter.")),
          ("output", Sch.Str("Only this output (name or nickname) of each component.")),
          ("layer", Sch.Str("Bake onto this layer, by full path (\"Site::Massing\"); made with its parents if missing. Default: the current layer.")),
          ("layers", Sch.Arr(Sch.Str("A layer path."), "Instead of \"layer\": one layer per branch of the data, in branch order (branch 0 to the first). " +
            "The count must match the branches of every output baked; made if missing.")),
          ("layerColours", Sch.Arr(Sch.Str("A colour like \"#FF8800\"."), "With \"layers\": each layer's colour, one per layer.")),
          ("colour", Sch.Str("Object colour, e.g. \"#FF8800\". Default: by layer.")),
          ("name", Sch.Str("Object name for everything baked.")),
          ("userText", Sch.Sub("Key and value text to attach to every baked object.", new System.Text.Json.Nodes.JsonObject()))), "ids"),
        Description = "Bake the current data of components or parameters into the Rhino document, as one Rhino Undo, with layer, colour, " +
                      "name and user text. Returns the Rhino ids. Dwight remembers what it baked from each id, so rh_unbake removes exactly that.",
      },
      new ToolDescriptor
      {
        Name = RhUnbake, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(
          ("ids", Sch.Arr(Sch.Int("A canvas id that rh_bake baked from."), "Remove what Dwight baked from these."))), "ids"),
        Description = "Remove from the Rhino document what rh_bake baked from these canvas ids in this session, as one Rhino Undo. Nothing else is touched.",
      },
      new ToolDescriptor
      {
        Name = RhReference, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(
          ("rhinoIds", Sch.Arr(Sch.Str("A Rhino id from rh_read or rh_command, e.g. \"r3\"."), "The Rhino objects to reference.")),
          ("into", Sch.Int("A free parameter on the canvas to hold them. Leave out to place a new Geometry parameter.")),
          ("x", Sch.Num("Canvas x for a new parameter.")),
          ("y", Sch.Num("Canvas y for a new parameter."))), "rhinoIds"),
        Description = "Reference Rhino objects into a Grasshopper parameter, as a person does with Set one/multiple, so the definition " +
                      "follows them when they change. One Ctrl-Z. Returns the parameter's id.",
      },
      new ToolDescriptor
      {
        Name = RhCapture,
        InputSchema = Sch.Object(Sch.Props(
          ("target", Sch.Str("viewport (default) or canvas.")),
          ("view", Sch.Str("For viewport: the view's name, e.g. \"Perspective\". Default: the active view.")),
          ("zoomExtents", Sch.Bool("For viewport: zoom to everything first.")),
          ("width", Sch.Int("For viewport: pixels (default 1200).")),
          ("height", Sch.Int("For viewport: pixels (default 800)."))), null),
        Description = "Save a picture of a Rhino viewport or of the Grasshopper canvas as a PNG, and return its path, so you can look at " +
                      "what was built. Works with no Grasshopper definition open (viewport).",
      },
      new ToolDescriptor
      {
        Name = Checkpoint,
        InputSchema = Sch.Object(Sch.Props(
          ("name", Sch.Str("A short name, e.g. \"before the facade\". Default: checkpoint N.")),
          ("list", Sch.Bool("Only list the checkpoints kept so far."))), null),
        Description = "Keep a named checkpoint of the whole definition and of what every output holds now, for this Rhino session. Take one " +
                      "before a big change. dw_rollback returns to it as one Ctrl-Z; dw_compare shows what changed since.",
      },
      new ToolDescriptor
      {
        Name = Rollback, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(
          ("name", Sch.Str("The checkpoint to return to. Default: the latest."))), null),
        Description = "Put the whole definition back to a checkpoint, as one Ctrl-Z. The state it replaces is kept as a checkpoint first. " +
                      "Prefer this to patching on top of a broken state. Call gh_verify after.",
      },
      new ToolDescriptor
      {
        Name = Compare,
        InputSchema = Sch.Object(Sch.Props(
          ("from", Sch.Str("A checkpoint's name. Default: the latest.")),
          ("to", Sch.Str("Another checkpoint's name, or \"now\" (the default)."))), null),
        Description = "Compare two checkpoints, or a checkpoint and now: objects added, removed, changed or only moved, and every output whose " +
                      "data changed, with its count, types and number range before and after. Changes nothing.",
      },
      new ToolDescriptor
      {
        Name = Test, Solves = true,
        InputSchema = Sch.Object(Sch.Props(
          ("settings", Sch.Arr(Sch.Sub("An input to set for the test, as in gh_set_inputs.", new System.Text.Json.Nodes.JsonObject()), "The test's inputs, as gh_set_inputs takes them.")),
          ("checks", Sch.Arr(Sch.Sub("An expectation, as in gh_verify.", new System.Text.Json.Nodes.JsonObject()), "What the outputs should hold with those inputs, as gh_verify takes them."))), "settings", "checks"),
        Description = "Try the definition with other inputs: set them, solve, check the outputs against your expectations (as gh_verify), " +
                      "then put the inputs back. Leaves nothing changed and nothing on the undo stack. Use it on a definition's main inputs " +
                      "before handing it back.",
      },
      new ToolDescriptor
      {
        Name = Sweep, Solves = true,
        InputSchema = Sch.Object(Sch.Props(
          ("id", Sch.Int("A Number Slider's id.")),
          ("from", Sch.Num("Start value. Default: the slider's minimum.")),
          ("to", Sch.Num("End value. Default: the slider's maximum.")),
          ("steps", Sch.Int("How many values, both ends included (2 to " + MaxSweepSteps + ", default 5).")),
          ("checks", Sch.Arr(Sch.Sub("An expectation, as in gh_verify.", new System.Text.Json.Nodes.JsonObject()), "What must hold at every step, as gh_verify takes them."))), "id", "checks"),
        Description = "Walk a Number Slider through a range, solving and checking at every step (as gh_verify), then put it back. Returns " +
                      "each step's pass or fail, its time, and the first failing value. Use it on any slider whose range could break the definition.",
      },
      new ToolDescriptor
      {
        Name = Diagnose,
        InputSchema = Sch.Object(Sch.Props(
          ("ids", Sch.Arr(Sch.Int(), "Components to scope to, with everything upstream of them. Omit for the whole definition.")),
          ("timing", Sch.Bool("Also report where the solve time goes: the slowest components and each region's share (default false).")),
          ("limit", Sch.Int("With timing, how many components to list (default 10).")))),
        Description = "What is broken, found by Dwight rather than guessed: every runtime error and warning, plus silent failures " +
                      "(components that solve green but output nothing), with the root causes marked. The complete list for the scope, " +
                      "from the last solution; it does not solve (call gh_solve first after a change). With timing, it adds where the " +
                      "solve time goes, from each component's last compute. Changes nothing.",
      },
      new ToolDescriptor
      {
        Name = Geometry,
        InputSchema = Sch.Object(Sch.Props(
          ("check", Sch.Enum("\"summary\": each object's type, bounding box, validity, counts and size. \"mesh\": a mesh's defects by class. " +
                             "\"brep\": a brep's soundness, solidity and open edges. \"naked_edges\": where a mesh or brep is open. " +
                             "\"intersections\": which objects intersect (\"against\" another output, or each other). \"mass\": length, " +
                             "area, volume and centroid. \"spatial\": objects by where they are (\"near\", \"within\" or \"overlapping\").",
                             "summary", "mesh", "brep", "naked_edges", "intersections", "mass", "spatial")),
          ("id", Sch.Int("The component whose output holds the geometry.")),
          ("param", Sch.Str("Which output, when the component has more than one.")),
          ("skip", Sch.Int("Objects to skip, for paging.")),
          ("limit", Sch.Int("Objects per call, at most 25.")),
          ("k", Sch.Int("For naked_edges: locations per object, at most 10 (default 5).")),
          ("against", Sch.Sub("For intersections: another output to test against.", Sch.Props(("id", Sch.Int()), ("param", Sch.Str())), "id")),
          ("near", Sch.Arr(Sch.Num(), "For spatial: a point [x,y,z].")),
          ("within", Sch.Sub("For spatial: a box.", Sch.Props(("min", Sch.Arr(Sch.Num())), ("max", Sch.Arr(Sch.Num()))))),
          ("overlapping", Sch.Sub("For spatial: another object by component id, output and index.", Sch.Props(
            ("id", Sch.Int()), ("param", Sch.Str()), ("index", Sch.Int()))))), "check", "id"),
        Description = "Check the geometry on a component's output: soundness of meshes and breps, open edges, intersections, mass " +
                      "properties, or where objects are. Returns facts, never geometry, from the last solution (it does not solve). " +
                      "Use it after a change that makes geometry the person will build from. Changes nothing.",
      },
      new ToolDescriptor
      {
        Name = Show,
        InputSchema = Sch.Object(Sch.Props(
          ("ids", Sch.Arr(Sch.Int(), "Component ids, at most 60.")),
          ("dim", Sch.Bool("True to dim the rest of the canvas so these stand out (default false)."))), "ids"),
        Description = "Light the named components on the canvas so the person sees what you are talking about. Use it when you " +
                      "explain part of the definition. Changes nothing in the definition.",
      },
      new ToolDescriptor
      {
        Name = Guide,
        InputSchema = Sch.Object(Sch.Props(
          ("name", Sch.Str("A skill's name from the catalogue, e.g. \"gh-data-trees\". Omit for the catalogue.")),
          ("file", Sch.Str("One of the skill's own files, as its body lists them, e.g. \"references/paths.md\"."))), null),
        Description = "Read Dwight's skills: how-to guides for Grasshopper and Rhino work with these tools (data trees, building, scripting, " +
                      "debugging, Rhino commands, baking and more). With no name, the list; with a name, that skill. Read the skill before a " +
                      "task it covers. Changes nothing and needs no open document.",
      },
      new ToolDescriptor
      {
        Name = Memory, Mutates = true,
        InputSchema = Sch.Object(Sch.Props(
          ("command", Sch.Enum("What to do.", "view", "create", "str_replace", "insert", "delete", "rename")),
          ("path", Sch.Str("/user/user.md, /user/workflow.md, /project/project.md, /file/resume.md, or a folder (/user, /project, /file, /) to view.")),
          ("file_text", Sch.Str("create: the whole new text.")),
          ("old_str", Sch.Str("str_replace: the exact text to replace; it must appear once.")),
          ("new_str", Sch.Str("str_replace: the text to put in its place.")),
          ("insert_line", Sch.Int("insert: 0 for the top, or the line to insert after.")),
          ("insert_text", Sch.Str("insert: the text to insert.")),
          ("view_range", Sch.Arr(Sch.Int(), "view: [first, last] line, -1 for the end.")),
          ("old_path", Sch.Str("rename: the file to move from.")),
          ("new_path", Sch.Str("rename: the empty file to move into.")),
          ("project", Sch.Str("Another project, by name, instead of this chat's."))), "command"),
        Description = "Read and write Dwight's memory for this person: who they are (/user/user.md), the rules of where they work " +
                      "(/user/workflow.md), this project (/project/project.md) and where this file was left (/file/resume.md). Plain " +
                      "Markdown kept on this computer, read at the start of every chat. Never save secrets; ask the person before saving " +
                      "personal data or company-confidential details. delete empties a file. Off unless the person turned on Projects (preview).",
      },
    };
  }
}
