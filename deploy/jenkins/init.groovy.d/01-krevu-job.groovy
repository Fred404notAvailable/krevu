import jenkins.model.*
import org.jenkinsci.plugins.workflow.job.WorkflowJob
import org.jenkinsci.plugins.workflow.cps.CpsFlowDefinition

def instance = Jenkins.getInstanceOrNull()
if (instance == null) return

def jobName = "krevu-pipeline"
def jf = new File("/workspace/Jenkinsfile")
if (!jf.exists()) {
    println("==> /workspace/Jenkinsfile not found; skipping job creation.")
    return
}

def job = instance.getItem(jobName)
if (job == null) {
    job = instance.createProject(WorkflowJob.class, jobName)
}
job.setDefinition(new CpsFlowDefinition(jf.getText("UTF-8"), false))
job.save()
instance.save()
println("==> Configured Jenkins job: ${jobName}")
