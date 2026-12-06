using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace AutoSfcGenerator.Generator.Models
{

 #region "Graph Structure and Parser"

    /// <summary>
    /// Represents a labeled edge in the graph.
    /// </summary>
    public class GraphEdge
    {
     public GraphNode Target { get; }
     public string Label { get; }
     public string ArrowSymbol { get; }
     public bool IsExplicitJump => ArrowSymbol == "-.->";

     public GraphEdge(GraphNode target, string label, string arrowSymbol = "-->")
     {
      Target = target;
      Label = label ?? string.Empty;
      ArrowSymbol = string.IsNullOrWhiteSpace(arrowSymbol) ? "-->" : arrowSymbol;
     }
    }


 /// <summary>
 /// Represents a node in the graph.
 /// </summary>
 public class GraphNode
 {
  public string Id { get; }
  public string Label { get; set; }
  public bool IsDecisionNode { get; set; } = false;
  public bool IsJumpNode { get; set; } = false;
  public string JumpTarget { get; set; } = string.Empty;
  public List<GraphNode> IncomingNodes { get; } = new List<GraphNode>();
  public List<GraphEdge> OutgoingEdges { get; } = new List<GraphEdge>();

  public GraphNode(string id, string label)
  {
   Id = id;
   Label = label ?? id;
  }

  public override string ToString() => $"Node({Id}[{Label}])";
 }




 #endregion

}
