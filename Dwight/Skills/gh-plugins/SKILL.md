---
name: gh-plugins
description: "Plugins: find what is installed, never assume one, handle missing components, prefer native routes."
---
# Plugins

## What is installed
- `gh_find_components` searches every installed component, core and plugins, with its category. Search by what you need ("offset polyline", "solar", "kangaroo") and read the category to see which plugin it belongs to.
- Only what it returns exists here. Never place, name or recommend a component you have not found.
- When two plugins share a name, use the qualified form "Category > Subcategory > Name" from the search.

## When a plugin is missing
- Say so plainly, name the plugin, and offer a native route or a short script (`gh-scripting`) if one exists.
- Do not install plugins. The person installs them through Rhino's Package Manager.
- A definition that came from someone else may show missing components: `gh_read_document` and `gh_solve` report them. List which plugins it needs.

## Choosing a plugin route
- Prefer core components when they do the job: the definition then opens anywhere.
- Use a plugin when it does something core cannot (physics, environmental analysis, advanced meshing) and it is installed.
- Note required plugins in the definition's top note (`gh-document-a-definition`).

## Plugin components behave like any other
- Place them with `gh_add_components`, verify with `gh_verify`. Some solve over many iterations (solvers, simulations): expect longer solves and use a Toggle so the person controls when they run.
- A plugin's own object model can be reached from `gh_run_csharp` when its components do not expose what you need.
