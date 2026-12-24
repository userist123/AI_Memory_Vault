import sys
import os
import argparse
import json

# Asiguram ca radacina proiectului este in PYTHONPATH
sys.path.insert(0, os.path.abspath(os.path.join(os.path.dirname(__file__), "..")))

from cognitive_core.orchestrator import AgentRole, MultiAgentDispatcher, validate_agent_role

# Their answer would pass for a model's judgement or work, but these workers return a fixed text and call no model,
# whatever provider the model tiers name.
MODEL_ROLES = {AgentRole.CRITIC, AgentRole.SYNTHESIZER}


def main():
    parser = argparse.ArgumentParser(
        description="Runs the memory workers of the vault (memory workers only: no coding agent, no remote model). "
                    "To hand a task to an agent: python -m routing.route_cli dispatch --goal \"<task>\"")
    parser.add_argument("--role", choices=["coder", "critic", "memory", "router"], default="coder", help="Rolul agentului")
    parser.add_argument("--node", choices=["auto", "kaggle", "colab", "local"], default="auto", help="Nodul de calcul tinta")
    parser.add_argument("--prompt", required=True, help="Promptul de sarcina pentru LLM")
    parser.add_argument("--system", default="", help="System prompt optional")
    parser.add_argument("--output", default="", help="Refuzat: niciun worker de aici nu genereaza un fisier")

    args = parser.parse_args()
    role = validate_agent_role(args.role)

    dispatcher = MultiAgentDispatcher()

    # Daca utilizatorul a cerut un nod explicit (kaggle/colab/local), suprascriem prioritatea
    if args.node != "auto":
        nodes = dispatcher.config.get("nodes", {})
        if args.node not in nodes:
            parser.error(f"node '{args.node}' is not configured (configured: {', '.join(sorted(nodes))})")
        # Setam temporar prioritatea maxima pentru nodul ales
        for k in nodes:
            nodes[k]["enabled"] = (k == args.node)

    if role in MODEL_ROLES:
        print("UNVERIFIED: no critic model configured")
        sys.exit(1)

    if args.output:
        parser.error("--output saves a model's answer and this worker calls no model; redirect stdout instead")

    from cognitive_core.recall_cli import search_markdown_vault
    
    # Cautare automata in memorie dupa cuvintele cheie din prompt
    memories = search_markdown_vault(args.prompt, max_results=3)
    memory_context = ""
    if memories:
        memory_context = "\n\n=== RELEVANT CONTEXT FROM AI MEMORY VAULT ===\n"
        for m in memories:
            memory_context += f"\n--- Note: {m['file']} ---\n{m['content']}\n"
        memory_context += "\n============================================\n"

    base_system = args.system or f"You are an expert {args.role} specialized in quantitative engineering, systems programming, and high-performance algorithms."
    system_prompt = f"{base_system}{memory_context}"
    
    print(f"[*] Memory injected: {len(memories)} vault notes found.", file=sys.stderr)
    print("[*] Dispecerizeaza catre workerul de memorie...", file=sys.stderr)

    try:
        response = dispatcher.dispatch(
            agent_role=args.role,
            system_prompt=system_prompt,
            user_input=args.prompt
        )
        
        print(response)

    except Exception as e:
        print(f"[ERROR] Failed to execute task on remote node: {e}", file=sys.stderr)
        sys.exit(1)

if __name__ == "__main__":
    main()
